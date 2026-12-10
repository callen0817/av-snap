using System;
using System.Collections.Generic;
using AV.Snap.Revit.Core.Math;
using AV.Snap.Revit.Core.Models;
using AV.Snap.Revit.Core.Serialization;
using Xunit;

namespace AV.Snap.Revit.Tests
{
    public sealed class ControlPointsAndTransformTests
    {
        [Fact]
        public void ControlPoints_RecoversExactYawAndTranslationInBothDirections()
        {
            var trueTf = RigidYawTransform.FromDegrees(112.4, new Vec3(15, 25, 0), new Vec3(-33.5, 91.2, 1.75));
            var movingPts = new[]
            {
                new Vec3(0, 0, 0),
                new Vec3(50, 0, 0),
                new Vec3(50, 40, 10),
                new Vec3(0, 40, 10)
            };

            var pairs = new List<ControlPointPair>();
            for (int i = 0; i < movingPts.Length; i++)
            {
                pairs.Add(new ControlPointPair
                {
                    Label = $"P{i + 1}",
                    MovingPointFeet = movingPts[i],
                    AnchorPointFeet = trueTf.Apply(movingPts[i])
                });
            }

            var options = new AlignmentOptions
            {
                Direction = AlignmentDirection.ModelToPointCloud,
                ZMode = ZAlignmentMode.AutoFitZ
            };

            AlignmentResult res = RigidRegistration.SolveFromControlPoints(pairs, options);

            Assert.Equal(AlignmentStatus.Validated, res.QaReport.Status);
            Assert.True(System.Math.Abs(res.Transform.YawDegrees - 112.4) < 1e-6);
            Assert.True(res.QaReport.RmsResidualFeet < 1e-9);

            // Reverse pairs for PointCloud -> Model direction and verify exact inverse
            var reversePairs = new List<ControlPointPair>();
            for (int i = 0; i < pairs.Count; i++)
            {
                reversePairs.Add(new ControlPointPair
                {
                    Label = $"R{i + 1}",
                    MovingPointFeet = pairs[i].AnchorPointFeet,
                    AnchorPointFeet = pairs[i].MovingPointFeet
                });
            }

            AlignmentResult revRes = RigidRegistration.SolveFromControlPoints(reversePairs, new AlignmentOptions
            {
                Direction = AlignmentDirection.PointCloudToModel,
                ZMode = ZAlignmentMode.AutoFitZ
            });

            RigidYawTransform roundTrip = res.Transform.Compose(revRes.Transform);
            Assert.True(System.Math.Abs(roundTrip.YawDegrees) < 1e-6);
            Assert.True(roundTrip.OriginTranslationFeet.Length < 1e-9);
        }

        [Fact]
        public void AlignmentJson_RoundTripsWithAvSnapDesktopMetreSchema()
        {
            var original = RigidYawTransform.FromDegrees(-73.25, new Vec3(12.5, -8.0, 3.0), new Vec3(40.0, 120.0, -2.5));
            var doc = new AlignmentReportDocument
            {
                AnchorDescription = "Main Scan.rcp",
                MovingDescription = "Arch.rvt, Struct.rvt",
                Direction = AlignmentDirection.ModelToPointCloud,
                Transform = original,
                Approved = true,
                ApprovalNote = "Verified in plan and section",
                QaReport = new AlignmentQaReport
                {
                    Status = AlignmentStatus.Validated,
                    Method = "Auto-Align",
                    ForwardOverlap = 0.88,
                    ReverseOverlap = 0.82,
                    MedianResidualFeet = 0.08,
                    P95ResidualFeet = 0.21,
                    Summary = "Validated"
                }
            };

            string json = AlignmentReportSerializer.Serialize(doc);
            Assert.Contains("\"schema_version\": 1", json);
            Assert.Contains("\"translation_units\": \"metres\"", json);

            AlignmentReportDocument restored = AlignmentReportSerializer.Deserialize(json, original.PivotFeet);

            Assert.True(System.Math.Abs(restored.Transform.YawDegrees - original.YawDegrees) < 1e-6);
            Assert.True(Vec3.Distance(restored.Transform.OriginTranslationFeet, original.OriginTranslationFeet) < 1e-6);
            Assert.Equal(AlignmentStatus.Validated, restored.QaReport.Status);
            Assert.True(restored.Approved);
        }

        [Fact]
        public void FromMatrix4x4Metres_RejectsScaledOrShearedNonRigidMatrix()
        {
            var scaled = new double[,]
            {
                { 1.05, 0, 0, 0 },
                { 0, 1.05, 0, 0 },
                { 0, 0, 1.05, 0 },
                { 0, 0, 0, 1 }
            };

            Assert.Throws<ArgumentException>(() => RigidYawTransform.FromMatrix4x4Metres(scaled));
        }

        [Fact]
        public void FromMatrix4x4Metres_DetectsOutOfPlumbTiltAndProjectsCleanlyToYaw()
        {
            // 2-degree pitch around X combined with 30-degree yaw around Z
            double yaw = 30.0 * System.Math.PI / 180.0;
            double tilt = 2.0 * System.Math.PI / 180.0;
            double cy = System.Math.Cos(yaw), sy = System.Math.Sin(yaw);
            double ct = System.Math.Cos(tilt), st = System.Math.Sin(tilt);

            // R = Rz(yaw) * Rx(tilt)
            var m = new double[,]
            {
                { cy, -sy * ct,  sy * st, 10.0 },
                { sy,  cy * ct, -cy * st, 20.0 },
                {  0,       st,       ct,  1.0 },
                {  0,        0,        0,  1.0 }
            };

            RigidYawTransform projected = RigidYawTransform.FromMatrix4x4Metres(m);
            Assert.True(System.Math.Abs(projected.YawDegrees - 30.0) < 0.05);
            Assert.True(System.Math.Abs(projected.ProjectedTiltDegrees - 2.0) < 0.05);
        }
    }
}
