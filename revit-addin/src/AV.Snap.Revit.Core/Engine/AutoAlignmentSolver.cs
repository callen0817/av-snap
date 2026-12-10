using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AV.Snap.Revit.Core.Math;
using AV.Snap.Revit.Core.Models;

namespace AV.Snap.Revit.Core.Engine
{
    /// <summary>
    /// Generic, project-agnostic coarse-to-fine rigid alignment engine (Yaw + XY + configurable Z).
    /// Works identically in both directions: Model-to-PointCloud and PointCloud-to-Model,
    /// across any orientation (0-360 deg), any translation offset, and partial or full overlap.
    /// </summary>
    public static class AutoAlignmentSolver
    {
        private readonly struct Point2D
        {
            public readonly double X;
            public readonly double Y;
            public Point2D(double x, double y) { X = x; Y = y; }
        }

        private sealed class CandidateHypothesis
        {
            public double YawRadians;
            public double Tx;
            public double Ty;
            public double CoarseScore;
        }

        private sealed class RefinedCandidate
        {
            public RigidYawTransform Transform = RigidYawTransform.Identity;
            public double ForwardOverlap;
            public double ReverseOverlap;
            public double BidirectionalOverlap => System.Math.Min(ForwardOverlap, ReverseOverlap);
            public double MedianResidualFeet;
            public double P95ResidualFeet;
            public double RmsResidualFeet;
            public int InlierCount;
            public double CompositeScore;
        }

        public static AlignmentResult Align(
            IReadOnlyList<PointSample> anchorSamples,
            IReadOnlyList<PointSample> movingSamples,
            AlignmentOptions options,
            Action<string>? progressCallback = null)
        {
            if (anchorSamples == null || anchorSamples.Count < 10)
                throw new ArgumentException("Anchor dataset contains too few geometric points (minimum 10).", nameof(anchorSamples));
            if (movingSamples == null || movingSamples.Count < 10)
                throw new ArgumentException("Moving dataset contains too few geometric points (minimum 10).", nameof(movingSamples));
            if (options == null)
                throw new ArgumentNullException(nameof(options));

            // 1. Optional elevation filtering
            List<Vec3> rawAnchor = FilterByElevation(anchorSamples, options);
            List<Vec3> rawMoving = FilterByElevation(movingSamples, options);

            if (rawAnchor.Count < 10 || rawMoving.Count < 10)
            {
                // Fallback to unfiltered if elevation slice excluded everything
                rawAnchor = anchorSamples.Where(s => s.Position.IsFinite).Select(s => s.Position).ToList();
                rawMoving = movingSamples.Where(s => s.Position.IsFinite).Select(s => s.Position).ToList();
            }

            // Preset budgets (in Revit internal feet)
            double fineVoxel;
            int maxFinePoints;
            double yawStepDeg;
            int topK;
            double[] icpRadii;

            switch (options.Preset)
            {
                case AlignmentPreset.Fast:
                    fineVoxel = 0.65;
                    maxFinePoints = 4500;
                    yawStepDeg = 6.0;
                    topK = 5;
                    icpRadii = new[] { 8.0, 3.0, 1.0 };
                    break;
                case AlignmentPreset.Quality:
                    fineVoxel = 0.30;
                    maxFinePoints = 14000;
                    yawStepDeg = 3.0;
                    topK = 10;
                    icpRadii = new[] { 10.0, 4.0, 1.5, 0.55, 0.25 };
                    break;
                case AlignmentPreset.Balanced:
                default:
                    fineVoxel = 0.45;
                    maxFinePoints = 8500;
                    yawStepDeg = 4.0;
                    topK = 8;
                    icpRadii = new[] { 8.0, 3.0, 1.2, 0.40 };
                    break;
            }

            progressCallback?.Invoke("Downsampling anchor and moving geometry...");
            List<Vec3> anchorFine = SpatialHashGrid3D.VoxelDownsample(rawAnchor, fineVoxel, maxFinePoints);
            List<Vec3> movingFine = SpatialHashGrid3D.VoxelDownsample(rawMoving, fineVoxel, maxFinePoints);

            if (anchorFine.Count < 6 || movingFine.Count < 6)
            {
                return BuildFailedResult(options.Direction, anchorFine.Count, movingFine.Count, "Insufficient distinct geometry after voxel downsampling.");
            }

            Vec3 movingCentroid = ComputeCentroid(movingFine);
            Vec3 anchorCentroid = ComputeCentroid(anchorFine);

            // 2. Build 2D architectural wall-emphasized footprints for global yaw + XY search
            progressCallback?.Invoke("Building 2D architectural footprint and distance field...");
            List<Point2D> anchor2D = ExtractArchitecturalFootprint2D(anchorSamples, rawAnchor, cellSizeFeet: 1.5, maxPoints: 1800);
            List<Point2D> moving2D = ExtractArchitecturalFootprint2D(movingSamples, rawMoving, cellSizeFeet: 1.5, maxPoints: 900);

            var distanceField = BuildDistanceField2D(anchor2D);
            Point2D anchor2DCentroid = ComputeCentroid2D(anchor2D);
            Point2D moving2DCentroid = ComputeCentroid2D(moving2D);

            // 3. Global Yaw + Translation Search (full 360° by default, or user-guided window)
            progressCallback?.Invoke(options.UseYawHint
                ? string.Format(CultureInfo.InvariantCulture, "Searching yaw window ({0:F1}° ± {1:F1}°)...", options.InitialYawHintDegrees, options.YawSearchHalfWindowDegrees)
                : "Running global 360° yaw and XY search...");

            List<double> yawAnglesRad = BuildYawCandidates(options, yawStepDeg);
            List<CandidateHypothesis> coarseHypotheses = RunGlobalCoarseSearch2D(
                anchor2D,
                moving2D,
                anchor2DCentroid,
                moving2DCentroid,
                distanceField,
                yawAnglesRad,
                topK);

            if (coarseHypotheses.Count == 0)
            {
                return BuildFailedResult(options.Direction, anchorFine.Count, movingFine.Count, "Global coarse search found no valid alignment hypotheses.");
            }

            // 4. Multi-scale robust trimmed ICP refinement on each top-K hypothesis
            progressCallback?.Invoke(string.Format(CultureInfo.InvariantCulture, "Refining top {0} alignment hypotheses...", coarseHypotheses.Count));

            double initialDz = ComputeInitialZOffset(anchorFine, movingFine, options);
            var anchorGridsByRadius = new Dictionary<double, SpatialHashGrid3D>();
            foreach (double r in icpRadii)
            {
                double cell = System.Math.Max(0.4, r * 0.5);
                if (!anchorGridsByRadius.ContainsKey(r))
                    anchorGridsByRadius[r] = new SpatialHashGrid3D(anchorFine, cell);
            }

            const double evalToleranceFeet = 0.55; // ~16.8 cm architectural scan-to-BIM overlap threshold
            var evalAnchorGrid = new SpatialHashGrid3D(anchorFine, evalToleranceFeet);
            List<Vec3> icpMovingSubset = SpatialHashGrid3D.UniformSubsample(movingFine, System.Math.Min(movingFine.Count, 3500));
            List<Vec3> evalAnchorSubset = SpatialHashGrid3D.UniformSubsample(anchorFine, System.Math.Min(anchorFine.Count, 4000));

            var refinedList = new List<RefinedCandidate>(coarseHypotheses.Count);
            foreach (var h in coarseHypotheses)
            {
                var initTransform = RigidYawTransform.FromOrigin(h.YawRadians, new Vec3(h.Tx, h.Ty, initialDz));
                RigidYawTransform refined = RefineWithRobustIcp(
                    anchorFine,
                    icpMovingSubset,
                    initTransform,
                    icpRadii,
                    anchorGridsByRadius,
                    options);

                RefinedCandidate evaluated = EvaluateCandidate(
                    refined.WithPivot(movingCentroid),
                    anchorFine,
                    evalAnchorSubset,
                    movingFine,
                    evalAnchorGrid,
                    evalToleranceFeet,
                    options.ZMode);

                refinedList.Add(evaluated);
            }

            refinedList.Sort((a, b) => b.CompositeScore.CompareTo(a.CompositeScore));
            RefinedCandidate best = refinedList[0];

            // Check for distinct competing solutions (e.g., 180-degree symmetric building)
            RefinedCandidate? distinctRunnerUp = null;
            for (int i = 1; i < refinedList.Count; i++)
            {
                double yawDiffDeg = System.Math.Abs(RigidYawTransform.NormalizeDegrees(best.Transform.YawDegrees - refinedList[i].Transform.YawDegrees));
                double transDiff = Vec3.DistanceXY(best.Transform.OriginTranslationFeet, refinedList[i].Transform.OriginTranslationFeet);
                if (yawDiffDeg >= 10.0 || transDiff >= 4.0)
                {
                    distinctRunnerUp = refinedList[i];
                    break;
                }
            }

            var qa = new AlignmentQaReport
            {
                Method = string.Format(
                    CultureInfo.InvariantCulture,
                    "Auto-Align ({0}, {1}, {2})",
                    options.Preset,
                    options.UseYawHint ? "Yaw Window" : "Global 360°",
                    options.ZMode),
                AnchorSampleCount = anchorFine.Count,
                MovingSampleCount = movingFine.Count,
                InlierCount = best.InlierCount,
                ForwardOverlap = best.ForwardOverlap,
                ReverseOverlap = best.ReverseOverlap,
                MedianResidualFeet = best.MedianResidualFeet,
                P95ResidualFeet = best.P95ResidualFeet,
                RmsResidualFeet = best.RmsResidualFeet
            };

            if (distinctRunnerUp != null && best.CompositeScore > 1e-6)
            {
                qa.RunnerUpScoreRatio = distinctRunnerUp.CompositeScore / best.CompositeScore;
                qa.RunnerUpYawDeltaDegrees = System.Math.Abs(
                    RigidYawTransform.NormalizeDegrees(best.Transform.YawDegrees - distinctRunnerUp.Transform.YawDegrees));
            }

            double maxOverlap = System.Math.Max(best.ForwardOverlap, best.ReverseOverlap);
            if (maxOverlap < 0.15 || best.InlierCount < 15)
            {
                qa.Status = AlignmentStatus.Failed;
                qa.Warnings.Add("Very low overlap between model and point cloud. Check elevation slice, units, or try Control Points.");
            }
            else if (best.BidirectionalOverlap >= 0.45 && best.MedianResidualFeet <= 0.25 &&
                     (!qa.RunnerUpScoreRatio.HasValue || qa.RunnerUpScoreRatio.Value < 0.88))
            {
                qa.Status = AlignmentStatus.Validated;
            }
            else
            {
                qa.Status = AlignmentStatus.NeedsReview;
                if (qa.RunnerUpScoreRatio.HasValue && qa.RunnerUpScoreRatio.Value >= 0.88)
                {
                    qa.Warnings.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "Competing symmetric solution detected ({0:F1}° away, score ratio {1:P0}). Verify orientation visually before applying.",
                        qa.RunnerUpYawDeltaDegrees ?? 0.0,
                        qa.RunnerUpScoreRatio.Value));
                }
                if (best.BidirectionalOverlap < 0.45)
                {
                    qa.Warnings.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "Partial overlap detected (moving→anchor {0:P0}, anchor→moving {1:P0}). This is normal when the scan covers a subset of the building, but verify before committing.",
                        best.ForwardOverlap,
                        best.ReverseOverlap));
                }
                if (best.MedianResidualFeet > 0.25)
                {
                    qa.Warnings.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "Median inlier residual is {0}. Review in plan and section.",
                        UnitConverter.FormatDualLength(best.MedianResidualFeet)));
                }
            }

            qa.Summary = string.Format(
                CultureInfo.InvariantCulture,
                "{0} | Yaw: {1:F2}° CCW | Overlap: {2:P0}/{3:P0} | Median: {4} | P95: {5}",
                qa.Status,
                best.Transform.YawDegrees,
                best.ForwardOverlap,
                best.ReverseOverlap,
                UnitConverter.FormatDualLength(best.MedianResidualFeet),
                UnitConverter.FormatDualLength(best.P95ResidualFeet));

            return new AlignmentResult
            {
                Transform = best.Transform,
                QaReport = qa,
                Direction = options.Direction
            };
        }

        private static List<Vec3> FilterByElevation(IReadOnlyList<PointSample> samples, AlignmentOptions options)
        {
            var list = new List<Vec3>(samples.Count);
            for (int i = 0; i < samples.Count; i++)
            {
                Vec3 p = samples[i].Position;
                if (!p.IsFinite) continue;
                if (options.UseActiveElevationSlice && (p.Z < options.MinElevationFeet || p.Z > options.MaxElevationFeet))
                    continue;
                list.Add(p);
            }
            return list;
        }

        /// <summary>
        /// Extracts a crisp 2D XY plan footprint emphasizing vertical structural features (walls/columns)
        /// by selecting XY cells that span vertical height (or vertical normals when available).
        /// Falls back to full XY projection for flat/low-profile geometry.
        /// </summary>
        private static List<Point2D> ExtractArchitecturalFootprint2D(
            IReadOnlyList<PointSample> rawSamples,
            IReadOnlyList<Vec3> filteredPositions,
            double cellSizeFeet,
            int maxPoints)
        {
            double inv = 1.0 / cellSizeFeet;
            var cells = new Dictionary<long, (double sx, double sy, double minZ, double maxZ, int count, int verticalCount)>();

            bool useNormals = rawSamples.Count > 0 && rawSamples[0].HasNormal;
            if (useNormals && rawSamples.Count == filteredPositions.Count)
            {
                for (int i = 0; i < rawSamples.Count; i++)
                {
                    Vec3 p = rawSamples[i].Position;
                    if (!p.IsFinite) continue;
                    bool isVertical = rawSamples[i].HasNormal && System.Math.Abs(rawSamples[i].Normal.Z) < 0.45;
                    AccumulateCell2D(cells, p, inv, isVertical);
                }
            }
            else
            {
                for (int i = 0; i < filteredPositions.Count; i++)
                {
                    AccumulateCell2D(cells, filteredPositions[i], inv, isVerticalNormal: false);
                }
            }

            var verticalCells = new List<Point2D>(cells.Count);
            var allCells = new List<Point2D>(cells.Count);

            foreach (var kv in cells)
            {
                var c = kv.Value;
                var pt = new Point2D(c.sx / c.count, c.sy / c.count);
                allCells.Add(pt);
                if (c.verticalCount > 0 || (c.maxZ - c.minZ) >= 1.25)
                {
                    verticalCells.Add(pt);
                }
            }

            List<Point2D> chosen = verticalCells.Count >= System.Math.Max(25, allCells.Count / 10)
                ? verticalCells
                : allCells;

            if (chosen.Count > maxPoints)
            {
                var sub = new List<Point2D>(maxPoints);
                double stride = (double)chosen.Count / maxPoints;
                for (int i = 0; i < maxPoints; i++)
                {
                    int idx = (int)System.Math.Floor(i * stride);
                    if (idx >= chosen.Count) idx = chosen.Count - 1;
                    sub.Add(chosen[idx]);
                }
                return sub;
            }

            return chosen;
        }

        private static void AccumulateCell2D(
            Dictionary<long, (double sx, double sy, double minZ, double maxZ, int count, int verticalCount)> cells,
            Vec3 p,
            double inv,
            bool isVerticalNormal)
        {
            int ix = (int)System.Math.Floor(p.X * inv);
            int iy = (int)System.Math.Floor(p.Y * inv);
            long key = (((long)ix & 0xFFFFFFFFL) << 32) | ((long)iy & 0xFFFFFFFFL);

            if (cells.TryGetValue(key, out var c))
            {
                cells[key] = (
                    c.sx + p.X,
                    c.sy + p.Y,
                    System.Math.Min(c.minZ, p.Z),
                    System.Math.Max(c.maxZ, p.Z),
                    c.count + 1,
                    c.verticalCount + (isVerticalNormal ? 1 : 0));
            }
            else
            {
                cells[key] = (p.X, p.Y, p.Z, p.Z, 1, isVerticalNormal ? 1 : 0);
            }
        }

        private sealed class DistanceField2D
        {
            public double MinX;
            public double MinY;
            public double CellSize;
            public int Width;
            public int Height;
            public float[] Distances = Array.Empty<float>();

            public float Sample(double x, double y, float capDistance)
            {
                int ix = (int)System.Math.Floor((x - MinX) / CellSize);
                int iy = (int)System.Math.Floor((y - MinY) / CellSize);
                if (ix < 0 || ix >= Width || iy < 0 || iy >= Height)
                {
                    double dx = ix < 0 ? (MinX - x) : (ix >= Width ? (x - (MinX + (Width * CellSize))) : 0.0);
                    double dy = iy < 0 ? (MinY - y) : (iy >= Height ? (y - (MinY + (Height * CellSize))) : 0.0);
                    float outside = (float)System.Math.Sqrt((dx * dx) + (dy * dy)) + (float)CellSize;
                    return System.Math.Min(capDistance, outside);
                }
                float d = Distances[(iy * Width) + ix];
                return d > capDistance ? capDistance : d;
            }
        }

        private static DistanceField2D BuildDistanceField2D(IReadOnlyList<Point2D> anchor2D)
        {
            double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
            double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
            for (int i = 0; i < anchor2D.Count; i++)
            {
                if (anchor2D[i].X < minX) minX = anchor2D[i].X;
                if (anchor2D[i].X > maxX) maxX = anchor2D[i].X;
                if (anchor2D[i].Y < minY) minY = anchor2D[i].Y;
                if (anchor2D[i].Y > maxY) maxY = anchor2D[i].Y;
            }

            double span = System.Math.Max(maxX - minX, maxY - minY);
            double cellSize = System.Math.Max(1.0, System.Math.Min(3.5, span / 150.0));
            double pad = cellSize * 8.0;
            minX -= pad;
            minY -= pad;
            maxX += pad;
            maxY += pad;

            int width = System.Math.Max(4, (int)System.Math.Ceiling((maxX - minX) / cellSize) + 1);
            int height = System.Math.Max(4, (int)System.Math.Ceiling((maxY - minY) / cellSize) + 1);

            const float inf = 1e6f;
            var dist = new float[width * height];
            for (int i = 0; i < dist.Length; i++) dist[i] = inf;

            for (int i = 0; i < anchor2D.Count; i++)
            {
                int ix = (int)System.Math.Floor((anchor2D[i].X - minX) / cellSize);
                int iy = (int)System.Math.Floor((anchor2D[i].Y - minY) / cellSize);
                if (ix >= 0 && ix < width && iy >= 0 && iy < height)
                    dist[(iy * width) + ix] = 0f;
            }

            float ortho = (float)cellSize;
            float diag = (float)(cellSize * 1.41421356237);

            // Forward Chamfer pass
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width; x++)
                {
                    float d = dist[row + x];
                    if (d == 0f) continue;
                    if (x > 0) d = System.Math.Min(d, dist[row + x - 1] + ortho);
                    if (y > 0)
                    {
                        int prev = (y - 1) * width;
                        d = System.Math.Min(d, dist[prev + x] + ortho);
                        if (x > 0) d = System.Math.Min(d, dist[prev + x - 1] + diag);
                        if (x + 1 < width) d = System.Math.Min(d, dist[prev + x + 1] + diag);
                    }
                    dist[row + x] = d;
                }
            }

            // Backward Chamfer pass
            for (int y = height - 1; y >= 0; y--)
            {
                int row = y * width;
                for (int x = width - 1; x >= 0; x--)
                {
                    float d = dist[row + x];
                    if (x + 1 < width) d = System.Math.Min(d, dist[row + x + 1] + ortho);
                    if (y + 1 < height)
                    {
                        int next = (y + 1) * width;
                        d = System.Math.Min(d, dist[next + x] + ortho);
                        if (x > 0) d = System.Math.Min(d, dist[next + x - 1] + diag);
                        if (x + 1 < width) d = System.Math.Min(d, dist[next + x + 1] + diag);
                    }
                    dist[row + x] = d;
                }
            }

            return new DistanceField2D
            {
                MinX = minX,
                MinY = minY,
                CellSize = cellSize,
                Width = width,
                Height = height,
                Distances = dist
            };
        }

        private static List<double> BuildYawCandidates(AlignmentOptions options, double stepDeg)
        {
            var angles = new List<double>();
            if (options.UseYawHint)
            {
                double half = System.Math.Max(1.0, System.Math.Min(180.0, System.Math.Abs(options.YawSearchHalfWindowDegrees)));
                double fineStep = System.Math.Min(stepDeg, System.Math.Max(1.0, half / 15.0));
                for (double delta = -half; delta <= half + 1e-6; delta += fineStep)
                {
                    double deg = RigidYawTransform.NormalizeDegrees(options.InitialYawHintDegrees + delta);
                    angles.Add(deg * (System.Math.PI / 180.0));
                }
            }
            else
            {
                for (double deg = 0.0; deg < 360.0 - 1e-6; deg += stepDeg)
                {
                    angles.Add(RigidYawTransform.NormalizeRadians(deg * (System.Math.PI / 180.0)));
                }
            }
            return angles;
        }

        private static List<CandidateHypothesis> RunGlobalCoarseSearch2D(
            IReadOnlyList<Point2D> anchor2D,
            IReadOnlyList<Point2D> moving2D,
            Point2D anchorCentroid,
            Point2D movingCentroid,
            DistanceField2D field,
            IReadOnlyList<double> yawCandidatesRad,
            int topK)
        {
            // Compact voting subsets for fast Hough translation peaks (handles partial overlap!)
            var voteAnchor = Subsample2D(anchor2D, 140);
            var voteMoving = Subsample2D(moving2D, 140);
            var scoreMoving = Subsample2D(moving2D, 450);

            double voteBin = System.Math.Max(2.5, field.CellSize * 2.2);
            double invVoteBin = 1.0 / voteBin;
            float capDist = (float)System.Math.Max(6.0, field.CellSize * 4.5);

            var all = new List<CandidateHypothesis>(yawCandidatesRad.Count * 2);
            var voteCounts = new Dictionary<long, (int count, double sumTx, double sumTy)>(4096);

            foreach (double yaw in yawCandidatesRad)
            {
                double cosY = System.Math.Cos(yaw);
                double sinY = System.Math.Sin(yaw);

                // 1) Centroid-aligned translation candidate
                double rotCx = (cosY * movingCentroid.X) - (sinY * movingCentroid.Y);
                double rotCy = (sinY * movingCentroid.X) + (cosY * movingCentroid.Y);
                double txCent = anchorCentroid.X - rotCx;
                double tyCent = anchorCentroid.Y - rotCy;

                double scoreCent = ScoreHypothesis2D(scoreMoving, cosY, sinY, txCent, tyCent, field, capDist);
                all.Add(new CandidateHypothesis { YawRadians = yaw, Tx = txCent, Ty = tyCent, CoarseScore = scoreCent });

                // 2) Hough 2D translation voting peak (finds exact offset even with partial overlap!)
                voteCounts.Clear();
                for (int i = 0; i < voteMoving.Count; i++)
                {
                    double rx = (cosY * voteMoving[i].X) - (sinY * voteMoving[i].Y);
                    double ry = (sinY * voteMoving[i].X) + (cosY * voteMoving[i].Y);

                    for (int j = 0; j < voteAnchor.Count; j++)
                    {
                        double tx = voteAnchor[j].X - rx;
                        double ty = voteAnchor[j].Y - ry;
                        int bx = (int)System.Math.Floor(tx * invVoteBin);
                        int by = (int)System.Math.Floor(ty * invVoteBin);
                        long key = (((long)bx & 0xFFFFFFFFL) << 32) | ((long)by & 0xFFFFFFFFL);

                        if (voteCounts.TryGetValue(key, out var acc))
                            voteCounts[key] = (acc.count + 1, acc.sumTx + tx, acc.sumTy + ty);
                        else
                            voteCounts[key] = (1, tx, ty);
                    }
                }

                // Take top 2 translation vote peaks
                int best1 = 0, best2 = 0;
                double tx1 = txCent, ty1 = tyCent, tx2 = txCent, ty2 = tyCent;
                foreach (var kv in voteCounts)
                {
                    var v = kv.Value;
                    if (v.count > best1)
                    {
                        best2 = best1; tx2 = tx1; ty2 = ty1;
                        best1 = v.count; tx1 = v.sumTx / v.count; ty1 = v.sumTy / v.count;
                    }
                    else if (v.count > best2)
                    {
                        best2 = v.count; tx2 = v.sumTx / v.count; ty2 = v.sumTy / v.count;
                    }
                }

                if (best1 > 0)
                {
                    double score1 = ScoreHypothesis2D(scoreMoving, cosY, sinY, tx1, ty1, field, capDist);
                    all.Add(new CandidateHypothesis { YawRadians = yaw, Tx = tx1, Ty = ty1, CoarseScore = score1 });
                }

                if (best2 > 0 && ((tx2 - tx1) * (tx2 - tx1) + (ty2 - ty1) * (ty2 - ty1)) > (voteBin * voteBin))
                {
                    double score2 = ScoreHypothesis2D(scoreMoving, cosY, sinY, tx2, ty2, field, capDist);
                    all.Add(new CandidateHypothesis { YawRadians = yaw, Tx = tx2, Ty = ty2, CoarseScore = score2 });
                }
            }

            // Sort descending by coarse score and apply angular/spatial non-max suppression
            all.Sort((a, b) => b.CoarseScore.CompareTo(a.CoarseScore));
            var selected = new List<CandidateHypothesis>(topK);

            for (int i = 0; i < all.Count && selected.Count < topK; i++)
            {
                var cand = all[i];
                bool tooClose = false;
                for (int j = 0; j < selected.Count; j++)
                {
                    double yawDiffDeg = System.Math.Abs(RigidYawTransform.NormalizeDegrees(
                        (cand.YawRadians - selected[j].YawRadians) * (180.0 / System.Math.PI)));
                    double distT = System.Math.Sqrt(((cand.Tx - selected[j].Tx) * (cand.Tx - selected[j].Tx))
                                                  + ((cand.Ty - selected[j].Ty) * (cand.Ty - selected[j].Ty)));
                    if (yawDiffDeg < 11.0 && distT < System.Math.Max(6.0, voteBin * 1.5))
                    {
                        tooClose = true;
                        break;
                    }
                }

                if (!tooClose)
                    selected.Add(cand);
            }

            return selected;
        }

        private static double ScoreHypothesis2D(
            IReadOnlyList<Point2D> moving2D,
            double cosY,
            double sinY,
            double tx,
            double ty,
            DistanceField2D field,
            float capDist)
        {
            double score = 0.0;
            float invCap = 1.0f / capDist;

            for (int i = 0; i < moving2D.Count; i++)
            {
                double x = (cosY * moving2D[i].X) - (sinY * moving2D[i].Y) + tx;
                double y = (sinY * moving2D[i].X) + (cosY * moving2D[i].Y) + ty;
                float d = field.Sample(x, y, capDist);
                float u = 1.0f - (d * invCap);
                // Quadratic truncated reward emphasizes tight wall overlap over distant points
                score += u * u;
            }

            return moving2D.Count > 0 ? score / moving2D.Count : 0.0;
        }

        private static double ComputeInitialZOffset(IReadOnlyList<Vec3> anchor, IReadOnlyList<Vec3> moving, AlignmentOptions options)
        {
            if (options.ZMode == ZAlignmentMode.LockZ) return 0.0;
            if (options.ZMode == ZAlignmentMode.ManualZOffset) return options.ManualZOffsetFeet;

            // Compare 20th-percentile elevation (typically primary floor slab level) for robust initial Z
            var az = anchor.Select(p => p.Z).OrderBy(z => z).ToList();
            var mz = moving.Select(p => p.Z).OrderBy(z => z).ToList();
            double aFloor = RigidRegistration.PercentileSorted(az, 0.20);
            double mFloor = RigidRegistration.PercentileSorted(mz, 0.20);
            return aFloor - mFloor;
        }

        private static RigidYawTransform RefineWithRobustIcp(
            IReadOnlyList<Vec3> anchorFine,
            IReadOnlyList<Vec3> movingSubset,
            RigidYawTransform initialTransform,
            double[] radii,
            Dictionary<double, SpatialHashGrid3D> anchorGridsByRadius,
            AlignmentOptions options)
        {
            RigidYawTransform current = initialTransform;
            var corrMoving = new List<Vec3>(movingSubset.Count);
            var corrAnchor = new List<Vec3>(movingSubset.Count);
            var corrWeights = new List<double>(movingSubset.Count);

            for (int stage = 0; stage < radii.Length; stage++)
            {
                double radius = radii[stage];
                SpatialHashGrid3D grid = anchorGridsByRadius[radius];
                int maxIters = stage == radii.Length - 1 ? 14 : 10;

                for (int iter = 0; iter < maxIters; iter++)
                {
                    corrMoving.Clear();
                    corrAnchor.Clear();
                    corrWeights.Clear();

                    for (int i = 0; i < movingSubset.Count; i++)
                    {
                        Vec3 mWorld = current.Apply(movingSubset[i]);
                        if (grid.TryFindNearest(mWorld, radius, out int aIdx, out double d2))
                        {
                            double d = System.Math.Sqrt(d2);
                            double rNorm = d / radius;
                            double w = (1.0 - (rNorm * rNorm));
                            w *= w; // Tukey biweight
                            if (w > 1e-4)
                            {
                                corrMoving.Add(movingSubset[i]);
                                corrAnchor.Add(anchorFine[aIdx]);
                                corrWeights.Add(w);
                            }
                        }
                    }

                    if (corrMoving.Count < 8)
                        break;

                    RigidYawTransform updated;
                    try
                    {
                        updated = RigidRegistration.SolveWeightedYawTransform(
                            corrMoving,
                            corrAnchor,
                            corrWeights,
                            options.ZMode,
                            options.ManualZOffsetFeet,
                            Vec3.Zero);
                    }
                    catch
                    {
                        break;
                    }

                    double dYawDeg = System.Math.Abs(RigidYawTransform.NormalizeDegrees(updated.YawDegrees - current.YawDegrees));
                    double dTrans = Vec3.Distance(updated.OriginTranslationFeet, current.OriginTranslationFeet);
                    current = updated;

                    if (dYawDeg < 0.005 && dTrans < 0.002)
                        break;
                }
            }

            return current;
        }

        private static RefinedCandidate EvaluateCandidate(
            RigidYawTransform candidate,
            IReadOnlyList<Vec3> anchorFine,
            IReadOnlyList<Vec3> evalAnchorSubset,
            IReadOnlyList<Vec3> movingFine,
            SpatialHashGrid3D evalAnchorGrid,
            double toleranceFeet,
            ZAlignmentMode zMode)
        {
            var inlierResiduals = new List<double>(movingFine.Count);
            double sumSq = 0.0;
            var transformedMoving = new Vec3[movingFine.Count];

            for (int i = 0; i < movingFine.Count; i++)
            {
                Vec3 p = candidate.Apply(movingFine[i]);
                transformedMoving[i] = p;
                if (evalAnchorGrid.TryFindNearest(p, toleranceFeet, out int aIdx, out double d2))
                {
                    double err = zMode == ZAlignmentMode.LockZ
                        ? Vec3.DistanceXY(p, anchorFine[aIdx])
                        : System.Math.Sqrt(d2);
                    if (err <= toleranceFeet)
                    {
                        inlierResiduals.Add(err);
                        sumSq += err * err;
                    }
                }
            }

            double forwardOverlap = movingFine.Count > 0 ? (double)inlierResiduals.Count / movingFine.Count : 0.0;

            // Reverse overlap (anchor -> transformed moving)
            var movingGrid = new SpatialHashGrid3D(transformedMoving, toleranceFeet);
            int revInliers = 0;
            for (int i = 0; i < evalAnchorSubset.Count; i++)
            {
                if (movingGrid.TryFindNearest(evalAnchorSubset[i], toleranceFeet, out _, out _))
                    revInliers++;
            }
            double reverseOverlap = evalAnchorSubset.Count > 0 ? (double)revInliers / evalAnchorSubset.Count : 0.0;

            inlierResiduals.Sort();
            double median = inlierResiduals.Count > 0 ? RigidRegistration.PercentileSorted(inlierResiduals, 0.50) : toleranceFeet;
            double p95 = inlierResiduals.Count > 0 ? RigidRegistration.PercentileSorted(inlierResiduals, 0.95) : toleranceFeet;
            double rms = inlierResiduals.Count > 0 ? System.Math.Sqrt(sumSq / inlierResiduals.Count) : toleranceFeet;

            // Composite score favors strong overlap (both full and partial) + tight median residual
            double overlapScore = (0.60 * System.Math.Max(forwardOverlap, reverseOverlap))
                                + (0.40 * System.Math.Min(forwardOverlap, reverseOverlap));
            double tightnessBonus = 1.0 - (0.5 * System.Math.Min(1.0, median / toleranceFeet));
            double composite = overlapScore * tightnessBonus;

            return new RefinedCandidate
            {
                Transform = candidate,
                ForwardOverlap = forwardOverlap,
                ReverseOverlap = reverseOverlap,
                MedianResidualFeet = median,
                P95ResidualFeet = p95,
                RmsResidualFeet = rms,
                InlierCount = inlierResiduals.Count,
                CompositeScore = composite
            };
        }

        private static AlignmentResult BuildFailedResult(AlignmentDirection direction, int anchorCount, int movingCount, string reason)
        {
            var qa = new AlignmentQaReport
            {
                Status = AlignmentStatus.Failed,
                AnchorSampleCount = anchorCount,
                MovingSampleCount = movingCount,
                Method = "Auto-Align",
                Summary = reason
            };
            qa.Warnings.Add(reason);

            return new AlignmentResult
            {
                Transform = RigidYawTransform.Identity,
                QaReport = qa,
                Direction = direction
            };
        }

        private static Vec3 ComputeCentroid(IReadOnlyList<Vec3> pts)
        {
            double x = 0, y = 0, z = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                x += pts[i].X;
                y += pts[i].Y;
                z += pts[i].Z;
            }
            double inv = pts.Count > 0 ? 1.0 / pts.Count : 0.0;
            return new Vec3(x * inv, y * inv, z * inv);
        }

        private static Point2D ComputeCentroid2D(IReadOnlyList<Point2D> pts)
        {
            double x = 0, y = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                x += pts[i].X;
                y += pts[i].Y;
            }
            double inv = pts.Count > 0 ? 1.0 / pts.Count : 0.0;
            return new Point2D(x * inv, y * inv);
        }

        private static List<Point2D> Subsample2D(IReadOnlyList<Point2D> pts, int maxCount)
        {
            if (pts.Count <= maxCount) return new List<Point2D>(pts);
            var list = new List<Point2D>(maxCount);
            double stride = (double)pts.Count / maxCount;
            for (int i = 0; i < maxCount; i++)
            {
                int idx = (int)System.Math.Floor(i * stride);
                if (idx >= pts.Count) idx = pts.Count - 1;
                list.Add(pts[idx]);
            }
            return list;
        }
    }
}
