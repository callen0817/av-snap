using System;
using System.Collections.Generic;
using System.Linq;
using AV.Snap.Revit.Core.Models;

namespace AV.Snap.Revit.Core.Math
{
    public static class RigidRegistration
    {
        /// <summary>
        /// Solves exact weighted 2D Kabsch (Yaw + XY) + Z translation from paired moving -> anchor points.
        /// Requires at least 2 non-coincident pairs.
        /// </summary>
        public static RigidYawTransform SolveWeightedYawTransform(
            IReadOnlyList<Vec3> movingPoints,
            IReadOnlyList<Vec3> anchorPoints,
            IReadOnlyList<double>? weights,
            ZAlignmentMode zMode,
            double manualZOffsetFeet = 0.0,
            Vec3? pivotFeet = null)
        {
            if (movingPoints == null) throw new ArgumentNullException(nameof(movingPoints));
            if (anchorPoints == null) throw new ArgumentNullException(nameof(anchorPoints));
            if (movingPoints.Count != anchorPoints.Count)
                throw new ArgumentException("Moving and anchor point lists must have the same length.");
            if (movingPoints.Count < 2)
                throw new ArgumentException("At least 2 corresponding point pairs are required to determine yaw and translation.");

            int n = movingPoints.Count;
            double weightSum = 0.0;
            double mx = 0.0, my = 0.0, mz = 0.0;
            double ax = 0.0, ay = 0.0, az = 0.0;

            for (int i = 0; i < n; i++)
            {
                double w = weights != null ? weights[i] : 1.0;
                if (w <= 0.0 || double.IsNaN(w) || double.IsInfinity(w)) continue;
                Vec3 m = movingPoints[i];
                Vec3 a = anchorPoints[i];
                if (!m.IsFinite || !a.IsFinite)
                    throw new ArgumentException("Control points must have finite coordinates.");

                weightSum += w;
                mx += w * m.X;
                my += w * m.Y;
                mz += w * m.Z;
                ax += w * a.X;
                ay += w * a.Y;
                az += w * a.Z;
            }

            if (weightSum <= 1e-12)
                throw new ArgumentException("Total correspondence weight must be positive.");

            Vec3 meanM = new Vec3(mx / weightSum, my / weightSum, mz / weightSum);
            Vec3 meanA = new Vec3(ax / weightSum, ay / weightSum, az / weightSum);

            // Closed-form 2D Kabsch rotation around +Z:
            // Maximize sum_i w_i * ((a_i - meanA) · (Rz(theta) * (m_i - meanM)))
            double cTerm = 0.0;
            double sTerm = 0.0;
            double spreadM = 0.0;
            double spreadA = 0.0;

            for (int i = 0; i < n; i++)
            {
                double w = weights != null ? weights[i] : 1.0;
                if (w <= 0.0) continue;

                double dmx = movingPoints[i].X - meanM.X;
                double dmy = movingPoints[i].Y - meanM.Y;
                double dax = anchorPoints[i].X - meanA.X;
                double day = anchorPoints[i].Y - meanA.Y;

                spreadM += w * ((dmx * dmx) + (dmy * dmy));
                spreadA += w * ((dax * dax) + (day * day));

                cTerm += w * ((dmx * dax) + (dmy * day));
                sTerm += w * ((dmx * day) - (dmy * dax));
            }

            if (spreadM < 1e-8 || spreadA < 1e-8)
                throw new ArgumentException("Control points must not be coincident in XY.");

            double yaw = System.Math.Atan2(sTerm, cTerm);
            double cosY = System.Math.Cos(yaw);
            double sinY = System.Math.Sin(yaw);

            double rotMeanMx = (cosY * meanM.X) - (sinY * meanM.Y);
            double rotMeanMy = (sinY * meanM.X) + (cosY * meanM.Y);

            double dz;
            if (zMode == ZAlignmentMode.LockZ)
            {
                dz = 0.0;
            }
            else if (zMode == ZAlignmentMode.ManualZOffset)
            {
                dz = manualZOffsetFeet;
            }
            else
            {
                // Robust median Z delta for >= 3 pairs, weighted mean for 2 pairs
                if (n >= 3)
                {
                    var zDeltas = new List<double>(n);
                    for (int i = 0; i < n; i++)
                    {
                        double w = weights != null ? weights[i] : 1.0;
                        if (w > 0.0)
                            zDeltas.Add(anchorPoints[i].Z - movingPoints[i].Z);
                    }
                    zDeltas.Sort();
                    dz = PercentileSorted(zDeltas, 0.50);
                }
                else
                {
                    dz = meanA.Z - meanM.Z;
                }
            }

            Vec3 originTranslation = new Vec3(meanA.X - rotMeanMx, meanA.Y - rotMeanMy, dz);
            var transform = RigidYawTransform.FromOrigin(yaw, originTranslation);
            return pivotFeet.HasValue ? transform.WithPivot(pivotFeet.Value) : transform.WithPivot(meanM);
        }

        /// <summary>
        /// Solves control point alignment and populates per-pair residuals and QA summary.
        /// </summary>
        public static AlignmentResult SolveFromControlPoints(
            IList<ControlPointPair> pairs,
            AlignmentOptions options,
            Vec3? sharedPivotFeet = null)
        {
            if (pairs == null || pairs.Count < 2)
                throw new ArgumentException("Provide at least 2 matching control point pairs.", nameof(pairs));

            var moving = pairs.Select(p => p.MovingPointFeet).ToList();
            var anchor = pairs.Select(p => p.AnchorPointFeet).ToList();

            var transform = SolveWeightedYawTransform(
                moving,
                anchor,
                weights: null,
                options.ZMode,
                options.ManualZOffsetFeet,
                sharedPivotFeet);

            var residuals = new List<double>(pairs.Count);
            double sumSq = 0.0;
            for (int i = 0; i < pairs.Count; i++)
            {
                Vec3 transformed = transform.Apply(pairs[i].MovingPointFeet);
                double err = options.ZMode == ZAlignmentMode.LockZ
                    ? Vec3.DistanceXY(transformed, pairs[i].AnchorPointFeet)
                    : Vec3.Distance(transformed, pairs[i].AnchorPointFeet);
                pairs[i].ResidualFeet = err;
                residuals.Add(err);
                sumSq += err * err;
            }

            residuals.Sort();
            double median = PercentileSorted(residuals, 0.50);
            double p95 = PercentileSorted(residuals, 0.95);
            double rms = System.Math.Sqrt(sumSq / pairs.Count);

            var qa = new AlignmentQaReport
            {
                Method = "Control Points (Rigid Yaw + XYZ)",
                AnchorSampleCount = pairs.Count,
                MovingSampleCount = pairs.Count,
                InlierCount = pairs.Count,
                ForwardOverlap = 1.0,
                ReverseOverlap = 1.0,
                MedianResidualFeet = median,
                P95ResidualFeet = p95,
                RmsResidualFeet = rms
            };

            if (pairs.Count == 2)
            {
                qa.Status = AlignmentStatus.NeedsReview;
                qa.Warnings.Add("Only 2 control point pairs were provided; add a 3rd well-spaced pair to cross-check angular and residual accuracy.");
            }
            else if (p95 <= 0.25) // ~75 mm
            {
                qa.Status = AlignmentStatus.Validated;
            }
            else if (p95 <= 1.0)
            {
                qa.Status = AlignmentStatus.NeedsReview;
                qa.Warnings.Add("Control point residuals exceed 0.25 ft (~75 mm). Verify correspondence picks before applying.");
            }
            else
            {
                qa.Status = AlignmentStatus.Failed;
                qa.Warnings.Add("Control point residuals exceed 1.0 ft (~300 mm). Check pair ordering or point selection.");
            }

            qa.Summary = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "{0} pairs | Yaw: {1:F3}° CCW | RMS: {2} | Median: {3} | P95: {4}",
                pairs.Count,
                transform.YawDegrees,
                UnitConverter.FormatDualLength(rms),
                UnitConverter.FormatDualLength(median),
                UnitConverter.FormatDualLength(p95));

            return new AlignmentResult
            {
                Transform = transform,
                QaReport = qa,
                Direction = options.Direction
            };
        }

        /// <summary>
        /// Verifies that applying <paramref name="transform"/> to a set of element anchor positions
        /// preserves all pairwise inter-element distances within tolerance (confirming locked relative alignment).
        /// </summary>
        public static double MaxRelativeDriftFeet(IReadOnlyList<Vec3> elementOriginsBefore, RigidYawTransform transform)
        {
            if (elementOriginsBefore == null || elementOriginsBefore.Count < 2)
                return 0.0;

            var after = elementOriginsBefore.Select(transform.Apply).ToArray();
            double maxDrift = 0.0;
            for (int i = 0; i < elementOriginsBefore.Count; i++)
            {
                for (int j = i + 1; j < elementOriginsBefore.Count; j++)
                {
                    double beforeDist = Vec3.Distance(elementOriginsBefore[i], elementOriginsBefore[j]);
                    double afterDist = Vec3.Distance(after[i], after[j]);
                    double drift = System.Math.Abs(afterDist - beforeDist);
                    if (drift > maxDrift) maxDrift = drift;
                }
            }
            return maxDrift;
        }

        public static double PercentileSorted(IReadOnlyList<double> sortedValues, double percentile)
        {
            if (sortedValues == null || sortedValues.Count == 0) return 0.0;
            if (sortedValues.Count == 1) return sortedValues[0];
            double clamped = System.Math.Max(0.0, System.Math.Min(1.0, percentile));
            double idx = clamped * (sortedValues.Count - 1);
            int lo = (int)System.Math.Floor(idx);
            int hi = (int)System.Math.Ceiling(idx);
            if (lo == hi) return sortedValues[lo];
            double t = idx - lo;
            return (sortedValues[lo] * (1.0 - t)) + (sortedValues[hi] * t);
        }
    }
}
