using System;
using System.Collections.Generic;
using System.Linq;
using AV.Snap.Revit.Core.Engine;
using AV.Snap.Revit.Core.Math;
using AV.Snap.Revit.Core.Models;
using Xunit;

namespace AV.Snap.Revit.Tests
{
    public sealed class AutoAlignmentTests
    {
        /// <summary>
        /// Generates a realistic asymmetric L-shaped multi-room building with exterior walls,
        /// interior partition walls, columns, and floor slab (completely generic geometry).
        /// </summary>
        private static List<PointSample> BuildSyntheticBuilding(double spacingFeet = 0.6)
        {
            var samples = new List<PointSample>();

            // L-shaped footprint walls: main wing 60x28 ft + north wing 24x32 ft, height 12 ft
            void AddWall(double x0, double y0, double x1, double y1, double z0 = 0.0, double z1 = 12.0)
            {
                double dx = x1 - x0;
                double dy = y1 - y0;
                double len = System.Math.Sqrt((dx * dx) + (dy * dy));
                Vec3 normal = new Vec3(-dy / len, dx / len, 0.0);
                int nL = System.Math.Max(2, (int)(len / spacingFeet));
                int nZ = System.Math.Max(2, (int)((z1 - z0) / (spacingFeet * 1.5)));
                for (int i = 0; i <= nL; i++)
                {
                    double t = (double)i / nL;
                    double x = x0 + (t * dx);
                    double y = y0 + (t * dy);
                    for (int k = 0; k <= nZ; k++)
                    {
                        double z = z0 + (((double)k / nZ) * (z1 - z0));
                        samples.Add(new PointSample(new Vec3(x, y, z), normal, hasNormal: true));
                    }
                }
            }

            // Perimeter of asymmetric L-shape
            AddWall(0, 0, 60, 0);
            AddWall(60, 0, 60, 28);
            AddWall(60, 28, 24, 28);
            AddWall(24, 28, 24, 60);
            AddWall(24, 60, 0, 60);
            AddWall(0, 60, 0, 0);

            // Asymmetric interior walls and stairwell core
            AddWall(20, 0, 20, 22);
            AddWall(42, 6, 42, 28);
            AddWall(0, 38, 18, 38);
            AddWall(10, 44, 24, 44);

            // Floor slab points at Z = 0
            for (double x = 2; x <= 58; x += spacingFeet * 3.0)
            {
                for (double y = 2; y <= 26; y += spacingFeet * 3.0)
                {
                    samples.Add(new PointSample(new Vec3(x, y, 0.0), new Vec3(0, 0, 1), hasNormal: true));
                }
            }

            return samples;
        }

        private static List<PointSample> TransformSamples(
            IReadOnlyList<PointSample> source,
            RigidYawTransform transform,
            bool stripNormals = false,
            double noiseStdFeet = 0.0,
            int seed = 42)
        {
            var rng = new Random(seed);
            var list = new List<PointSample>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                Vec3 p = transform.Apply(source[i].Position);
                if (noiseStdFeet > 0.0)
                {
                    p = new Vec3(
                        p.X + ((rng.NextDouble() - 0.5) * 2.0 * noiseStdFeet),
                        p.Y + ((rng.NextDouble() - 0.5) * 2.0 * noiseStdFeet),
                        p.Z + ((rng.NextDouble() - 0.5) * 2.0 * noiseStdFeet));
                }

                if (stripNormals)
                    list.Add(new PointSample(p));
                else
                    list.Add(new PointSample(p, transform.ApplyVector(source[i].Normal), source[i].HasNormal));
            }
            return list;
        }

        [Fact]
        public void ModelToPointCloud_Global360Search_RecoversLargeRotationAndNorthTranslation()
        {
            // Ground-truth building in "point cloud" world coordinates (anchor stays fixed)
            List<PointSample> anchorPointCloud = TransformSamples(
                BuildSyntheticBuilding(0.7),
                RigidYawTransform.Identity,
                stripNormals: true,
                noiseStdFeet: 0.04,
                seed: 101);

            // Misaligned Revit links need +98.7° CCW rotation, +85 ft North (+Y), -42 ft West (-X), Z nearly exact (+0.12 ft)
            var trueAlignment = RigidYawTransform.FromDegrees(98.7, new Vec3(20, 20, 0), new Vec3(-42.0, 85.0, 0.12));
            RigidYawTransform misalignedModelTransform = trueAlignment.Inverse();
            List<PointSample> movingModel = TransformSamples(BuildSyntheticBuilding(0.75), misalignedModelTransform);

            // Completely generic options: full 360° search (UseYawHint = false), NO project-specific values!
            var options = new AlignmentOptions
            {
                Direction = AlignmentDirection.ModelToPointCloud,
                Preset = AlignmentPreset.Balanced,
                ZMode = ZAlignmentMode.AutoFitZ,
                UseYawHint = false
            };

            AlignmentResult result = AutoAlignmentSolver.Align(anchorPointCloud, movingModel, options);

            Assert.NotEqual(AlignmentStatus.Failed, result.QaReport.Status);
            double yawErrorDeg = System.Math.Abs(RigidYawTransform.NormalizeDegrees(result.Transform.YawDegrees - trueAlignment.YawDegrees));
            Assert.True(yawErrorDeg < 0.75, $"Expected yaw within 0.75°, got {result.Transform.YawDegrees:F3}° vs {trueAlignment.YawDegrees:F3}°");

            // Verify transformed moving points match anchor closely
            Vec3 testPt = new Vec3(10, 15, 4);
            Vec3 expectedWorld = trueAlignment.Apply(misalignedModelTransform.Apply(testPt));
            Vec3 actualWorld = result.Transform.Apply(misalignedModelTransform.Apply(testPt));
            double posErr = Vec3.Distance(expectedWorld, actualWorld);
            Assert.True(posErr < 0.35, $"Expected position error < 0.35 ft, got {posErr:F3} ft");
        }

        [Fact]
        public void PointCloudToModel_Global360Search_RecoversArbitraryOrientationAndLockZ()
        {
            // Anchor = Fixed Revit Model; Moving = Unaligned Point Cloud
            List<PointSample> anchorModel = BuildSyntheticBuilding(0.75);

            // Point cloud needs -134.5° rotation and large XY shift, with LockZ preserving elevation
            var trueCloudToModel = RigidYawTransform.FromDegrees(-134.5, new Vec3(25, 25, 0), new Vec3(110.0, -64.0, 0.0));
            List<PointSample> movingCloud = TransformSamples(
                anchorModel,
                trueCloudToModel.Inverse(),
                stripNormals: true,
                noiseStdFeet: 0.05,
                seed: 202);

            var options = new AlignmentOptions
            {
                Direction = AlignmentDirection.PointCloudToModel,
                Preset = AlignmentPreset.Balanced,
                ZMode = ZAlignmentMode.LockZ,
                UseYawHint = false
            };

            AlignmentResult result = AutoAlignmentSolver.Align(anchorModel, movingCloud, options);

            Assert.NotEqual(AlignmentStatus.Failed, result.QaReport.Status);
            Assert.Equal(AlignmentDirection.PointCloudToModel, result.Direction);
            Assert.Equal(0.0, result.Transform.TranslationFeet.Z, precision: 6);

            double yawErrorDeg = System.Math.Abs(RigidYawTransform.NormalizeDegrees(result.Transform.YawDegrees - trueCloudToModel.YawDegrees));
            Assert.True(yawErrorDeg < 0.75, $"Expected yaw within 0.75°, got {result.Transform.YawDegrees:F3}° vs {trueCloudToModel.YawDegrees:F3}°");

            Vec3 probe = new Vec3(35, 12, 5);
            Vec3 expected = trueCloudToModel.Apply(trueCloudToModel.Inverse().Apply(probe));
            Vec3 actual = result.Transform.Apply(trueCloudToModel.Inverse().Apply(probe));
            Assert.True(Vec3.DistanceXY(expected, actual) < 0.35, $"Expected XY error < 0.35 ft, got {Vec3.DistanceXY(expected, actual):F3} ft");
        }

        [Fact]
        public void AutoAlign_HandlesPartialOverlapAndClutterOutliers()
        {
            List<PointSample> fullModel = BuildSyntheticBuilding(0.75);

            // Point cloud only scanned part of the building (X <= 38) + 20% random clutter noise
            var partialCloudBase = fullModel.Where(s => s.Position.X <= 38.0).ToList();
            var rng = new Random(303);
            int clutterCount = partialCloudBase.Count / 5;
            for (int i = 0; i < clutterCount; i++)
            {
                partialCloudBase.Add(new PointSample(new Vec3(
                    rng.NextDouble() * 38.0,
                    rng.NextDouble() * 60.0,
                    1.0 + (rng.NextDouble() * 8.0))));
            }

            var trueTransform = RigidYawTransform.FromDegrees(63.2, new Vec3(18, 25, 0), new Vec3(-75.0, 52.0, 3.5));
            List<PointSample> movingCloud = TransformSamples(partialCloudBase, trueTransform.Inverse(), stripNormals: true, noiseStdFeet: 0.04, seed: 404);

            var options = new AlignmentOptions
            {
                Direction = AlignmentDirection.PointCloudToModel,
                Preset = AlignmentPreset.Balanced,
                ZMode = ZAlignmentMode.AutoFitZ,
                UseYawHint = false
            };

            AlignmentResult result = AutoAlignmentSolver.Align(fullModel, movingCloud, options);

            Assert.NotEqual(AlignmentStatus.Failed, result.QaReport.Status);
            double yawErrorDeg = System.Math.Abs(RigidYawTransform.NormalizeDegrees(result.Transform.YawDegrees - trueTransform.YawDegrees));
            Assert.True(yawErrorDeg < 1.0, $"Expected partial-overlap yaw within 1.0°, got {result.Transform.YawDegrees:F3}° vs {trueTransform.YawDegrees:F3}°");
        }

        [Fact]
        public void MultipleMovingLinks_KeepExactRelativeAlignmentAfterRigidTransform()
        {
            // Simulate 3 Revit links placed at arbitrary relative offsets from each other
            var linkOrigins = new List<Vec3>
            {
                new Vec3(0.0, 0.0, 0.0),
                new Vec3(45.25, -18.75, 0.0),
                new Vec3(-12.5, 64.10, 14.5)
            };

            var rigidTransform = RigidYawTransform.FromDegrees(104.35, new Vec3(10.9, 15.1, 4.8), new Vec3(-28.4, 142.7, 0.05));
            double maxDrift = RigidRegistration.MaxRelativeDriftFeet(linkOrigins, rigidTransform);

            Assert.True(maxDrift < 1e-10, $"Expected zero relative drift across moved links, got {maxDrift}");

            // Also verify re-expressing around a different shared pivot yields identical transformed points
            RigidYawTransform altPivot = rigidTransform.WithPivot(new Vec3(500.0, -300.0, 20.0));
            foreach (Vec3 pt in linkOrigins)
            {
                Assert.True(Vec3.Distance(rigidTransform.Apply(pt), altPivot.Apply(pt)) < 1e-10);
            }
        }
    }
}
