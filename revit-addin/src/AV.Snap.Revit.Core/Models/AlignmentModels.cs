using System;
using System.Collections.Generic;
using System.Globalization;

namespace AV.Snap.Revit.Core.Models
{
    public enum AlignmentDirection
    {
        /// <summary>Anchor = Point Cloud(s); Moving = Revit Link model(s).</summary>
        ModelToPointCloud = 0,

        /// <summary>Anchor = Host Model and/or Revit Link(s); Moving = Point Cloud(s).</summary>
        PointCloudToModel = 1
    }

    public enum ZAlignmentMode
    {
        /// <summary>Estimate optimal vertical Z translation from inlier correspondences.</summary>
        AutoFitZ = 0,

        /// <summary>Keep current elevation unchanged (dZ = 0, align XY + Yaw only).</summary>
        LockZ = 1,

        /// <summary>Apply an explicit user-entered vertical offset.</summary>
        ManualZOffset = 2
    }

    public enum AlignmentPreset
    {
        Fast = 0,
        Balanced = 1,
        Quality = 2
    }

    public enum DisplayUnitSystem
    {
        AutoFromRevit = 0,
        Feet = 1,
        Metres = 2,
        Millimetres = 3
    }

    public enum AlignmentStatus
    {
        Validated = 0,
        NeedsReview = 1,
        Failed = 2
    }

    public readonly struct Vec3 : IEquatable<Vec3>
    {
        public double X { get; }
        public double Y { get; }
        public double Z { get; }

        public Vec3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static Vec3 Zero => new Vec3(0.0, 0.0, 0.0);

        public double LengthSquared => (X * X) + (Y * Y) + (Z * Z);
        public double Length => System.Math.Sqrt(LengthSquared);
        public double LengthXY => System.Math.Sqrt((X * X) + (Y * Y));

        public bool IsFinite => !double.IsNaN(X) && !double.IsInfinity(X)
                             && !double.IsNaN(Y) && !double.IsInfinity(Y)
                             && !double.IsNaN(Z) && !double.IsInfinity(Z);

        public Vec3 Normalized()
        {
            double len = Length;
            return len > 1e-12 ? new Vec3(X / len, Y / len, Z / len) : Zero;
        }

        public static double Distance(Vec3 a, Vec3 b) => (a - b).Length;
        public static double DistanceSquared(Vec3 a, Vec3 b) => (a - b).LengthSquared;
        public static double DistanceXY(Vec3 a, Vec3 b) => (a - b).LengthXY;
        public static double Dot(Vec3 a, Vec3 b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

        public static Vec3 Cross(Vec3 a, Vec3 b) => new Vec3(
            (a.Y * b.Z) - (a.Z * b.Y),
            (a.Z * b.X) - (a.X * b.Z),
            (a.X * b.Y) - (a.Y * b.X));

        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator -(Vec3 a) => new Vec3(-a.X, -a.Y, -a.Z);
        public static Vec3 operator *(Vec3 a, double s) => new Vec3(a.X * s, a.Y * s, a.Z * s);
        public static Vec3 operator *(double s, Vec3 a) => new Vec3(a.X * s, a.Y * s, a.Z * s);
        public static Vec3 operator /(Vec3 a, double s) => new Vec3(a.X / s, a.Y / s, a.Z / s);

        public bool Equals(Vec3 other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
        public override bool Equals(object? obj) => obj is Vec3 other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = (hash * 31) + X.GetHashCode();
                hash = (hash * 31) + Y.GetHashCode();
                hash = (hash * 31) + Z.GetHashCode();
                return hash;
            }
        }

        public override string ToString() =>
            string.Format(CultureInfo.InvariantCulture, "({0:F4}, {1:F4}, {2:F4})", X, Y, Z);
    }

    public readonly struct PointSample
    {
        public Vec3 Position { get; }
        public Vec3 Normal { get; }
        public bool HasNormal { get; }

        public PointSample(Vec3 position, Vec3 normal = default, bool hasNormal = false)
        {
            Position = position;
            Normal = normal;
            HasNormal = hasNormal;
        }
    }

    public sealed class ControlPointPair
    {
        public string Label { get; set; } = string.Empty;
        public Vec3 MovingPointFeet { get; set; }
        public Vec3 AnchorPointFeet { get; set; }
        public double ResidualFeet { get; set; }
    }

    /// <summary>
    /// Canonical Revit-safe rigid yaw + XYZ transformation in Revit internal feet.
    /// Applies: p' = Rz(YawRadians) * (p - PivotFeet) + PivotFeet + TranslationFeet.
    /// Equivalent to origin-referenced: p' = Rz(YawRadians) * p + OriginTranslationFeet.
    /// </summary>
    public sealed class RigidYawTransform
    {
        public const double FeetPerMetre = 1.0 / 0.3048;
        public const double MetresPerFoot = 0.3048;

        public double YawRadians { get; }
        public Vec3 PivotFeet { get; }
        public Vec3 TranslationFeet { get; }

        /// <summary>
        /// Non-zero only when imported from an external 6-DOF matrix that included roll/pitch tilt
        /// projected onto Revit's plumb Z-axis rotation.
        /// </summary>
        public double ProjectedTiltDegrees { get; }

        public double YawDegrees => NormalizeDegrees(YawRadians * (180.0 / System.Math.PI));

        public RigidYawTransform(
            double yawRadians,
            Vec3 pivotFeet,
            Vec3 translationFeet,
            double projectedTiltDegrees = 0.0)
        {
            if (double.IsNaN(yawRadians) || double.IsInfinity(yawRadians))
                throw new ArgumentOutOfRangeException(nameof(yawRadians), "Yaw angle must be finite.");
            if (!pivotFeet.IsFinite)
                throw new ArgumentOutOfRangeException(nameof(pivotFeet), "Pivot must be finite.");
            if (!translationFeet.IsFinite)
                throw new ArgumentOutOfRangeException(nameof(translationFeet), "Translation must be finite.");

            YawRadians = NormalizeRadians(yawRadians);
            PivotFeet = pivotFeet;
            TranslationFeet = translationFeet;
            ProjectedTiltDegrees = projectedTiltDegrees;
        }

        public static RigidYawTransform Identity => new RigidYawTransform(0.0, Vec3.Zero, Vec3.Zero);

        public static RigidYawTransform FromOrigin(double yawRadians, Vec3 originTranslationFeet, double projectedTiltDegrees = 0.0) =>
            new RigidYawTransform(yawRadians, Vec3.Zero, originTranslationFeet, projectedTiltDegrees);

        public static RigidYawTransform FromDegrees(double yawDegreesCcw, Vec3 pivotFeet, Vec3 translationFeet) =>
            new RigidYawTransform(yawDegreesCcw * (System.Math.PI / 180.0), pivotFeet, translationFeet);

        /// <summary>
        /// Equivalent translation vector when rotating around world origin (0,0,0):
        /// p' = Rz(yaw) * p + OriginTranslationFeet.
        /// </summary>
        public Vec3 OriginTranslationFeet
        {
            get
            {
                Vec3 rotPivot = RotateZ(PivotFeet, YawRadians);
                return (PivotFeet - rotPivot) + TranslationFeet;
            }
        }

        /// <summary>
        /// Re-expresses the exact same geometric rigid transform around a chosen shared pivot point.
        /// </summary>
        public RigidYawTransform WithPivot(Vec3 newPivotFeet)
        {
            Vec3 origT = OriginTranslationFeet;
            Vec3 rotNewPivot = RotateZ(newPivotFeet, YawRadians);
            Vec3 newTrans = origT + rotNewPivot - newPivotFeet;
            return new RigidYawTransform(YawRadians, newPivotFeet, newTrans, ProjectedTiltDegrees);
        }

        public Vec3 Apply(Vec3 pointFeet)
        {
            Vec3 shifted = pointFeet - PivotFeet;
            Vec3 rotated = RotateZ(shifted, YawRadians);
            return rotated + PivotFeet + TranslationFeet;
        }

        public Vec3 ApplyVector(Vec3 vector) => RotateZ(vector, YawRadians);

        /// <summary>Exact inverse rigid transform: Inverse().Apply(Apply(p)) == p.</summary>
        public RigidYawTransform Inverse()
        {
            double invYaw = -YawRadians;
            Vec3 origT = OriginTranslationFeet;
            Vec3 invOrigT = -RotateZ(origT, invYaw);
            return new RigidYawTransform(invYaw, Vec3.Zero, invOrigT, ProjectedTiltDegrees)
                .WithPivot(Apply(PivotFeet));
        }

        /// <summary>Returns a transform equivalent to applying this transform first, then <paramref name="next"/>.</summary>
        public RigidYawTransform Compose(RigidYawTransform next)
        {
            if (next == null) throw new ArgumentNullException(nameof(next));
            double combinedYaw = NormalizeRadians(YawRadians + next.YawRadians);
            Vec3 combinedOriginT = RotateZ(OriginTranslationFeet, next.YawRadians) + next.OriginTranslationFeet;
            return FromOrigin(combinedYaw, combinedOriginT, System.Math.Max(ProjectedTiltDegrees, next.ProjectedTiltDegrees));
        }

        /// <summary>
        /// Exports as a row-major 4x4 rigid transformation matrix in SI metres, matching AV Snap Desktop Studio.
        /// </summary>
        public double[,] ToMatrix4x4Metres()
        {
            double c = System.Math.Cos(YawRadians);
            double s = System.Math.Sin(YawRadians);
            Vec3 tMetres = OriginTranslationFeet * MetresPerFoot;
            return new double[,]
            {
                { c, -s, 0.0, tMetres.X },
                { s,  c, 0.0, tMetres.Y },
                { 0.0, 0.0, 1.0, tMetres.Z },
                { 0.0, 0.0, 0.0, 1.0 }
            };
        }

        /// <summary>
        /// Imports a 4x4 rigid transformation matrix (in SI metres, e.g. from AV Snap .alignment.json),
        /// validating rigidity and projecting to Revit's plumb Z-axis yaw + XYZ translation.
        /// </summary>
        public static RigidYawTransform FromMatrix4x4Metres(double[,] matrix, Vec3? pivotFeet = null)
        {
            if (matrix == null || matrix.GetLength(0) != 4 || matrix.GetLength(1) != 4)
                throw new ArgumentException("Expected a 4x4 transformation matrix.", nameof(matrix));

            for (int r = 0; r < 4; r++)
            {
                for (int c = 0; c < 4; c++)
                {
                    if (double.IsNaN(matrix[r, c]) || double.IsInfinity(matrix[r, c]))
                        throw new ArgumentException("Matrix contains non-finite entries.", nameof(matrix));
                }
            }

            if (System.Math.Abs(matrix[3, 0]) > 1e-6 || System.Math.Abs(matrix[3, 1]) > 1e-6 ||
                System.Math.Abs(matrix[3, 2]) > 1e-6 || System.Math.Abs(matrix[3, 3] - 1.0) > 1e-6)
            {
                throw new ArgumentException("Bottom row of 4x4 rigid matrix must be [0, 0, 0, 1].", nameof(matrix));
            }

            // Validate orthonormality and det = +1
            double det =
                (matrix[0, 0] * ((matrix[1, 1] * matrix[2, 2]) - (matrix[1, 2] * matrix[2, 1]))) -
                (matrix[0, 1] * ((matrix[1, 0] * matrix[2, 2]) - (matrix[1, 2] * matrix[2, 0]))) +
                (matrix[0, 2] * ((matrix[1, 0] * matrix[2, 1]) - (matrix[1, 1] * matrix[2, 0])));

            if (System.Math.Abs(det - 1.0) > 1e-4)
                throw new ArgumentException("Transformation matrix must be rigid (determinant +1, no scale/reflection).", nameof(matrix));

            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    double dot = (matrix[0, i] * matrix[0, j]) + (matrix[1, i] * matrix[1, j]) + (matrix[2, i] * matrix[2, j]);
                    double expected = i == j ? 1.0 : 0.0;
                    if (System.Math.Abs(dot - expected) > 1e-4)
                        throw new ArgumentException("Rotation submatrix is not orthonormal (no scale or shear allowed).", nameof(matrix));
                }
            }

            // Compute best-fit yaw around +Z and measure any out-of-plumb roll/pitch tilt
            double yaw = System.Math.Atan2(matrix[1, 0] - matrix[0, 1], matrix[0, 0] + matrix[1, 1]);
            double cosTilt = System.Math.Max(-1.0, System.Math.Min(1.0, matrix[2, 2]));
            double tiltDeg = System.Math.Acos(cosTilt) * (180.0 / System.Math.PI);

            Vec3 tFeet = new Vec3(
                matrix[0, 3] * FeetPerMetre,
                matrix[1, 3] * FeetPerMetre,
                matrix[2, 3] * FeetPerMetre);

            var result = FromOrigin(yaw, tFeet, tiltDeg);
            return pivotFeet.HasValue ? result.WithPivot(pivotFeet.Value) : result;
        }

        public static Vec3 RotateZ(Vec3 v, double yawRadians)
        {
            double c = System.Math.Cos(yawRadians);
            double s = System.Math.Sin(yawRadians);
            return new Vec3((c * v.X) - (s * v.Y), (s * v.X) + (c * v.Y), v.Z);
        }

        public static double NormalizeRadians(double radians)
        {
            double twoPi = 2.0 * System.Math.PI;
            double r = radians % twoPi;
            if (r > System.Math.PI) r -= twoPi;
            if (r <= -System.Math.PI) r += twoPi;
            return r;
        }

        public static double NormalizeDegrees(double degrees)
        {
            double d = degrees % 360.0;
            if (d > 180.0) d -= 360.0;
            if (d <= -180.0) d += 360.0;
            return d;
        }
    }

    public sealed class AlignmentOptions
    {
        public AlignmentDirection Direction { get; set; } = AlignmentDirection.ModelToPointCloud;
        public AlignmentPreset Preset { get; set; } = AlignmentPreset.Balanced;
        public ZAlignmentMode ZMode { get; set; } = ZAlignmentMode.AutoFitZ;
        public double ManualZOffsetFeet { get; set; } = 0.0;

        /// <summary>
        /// When false (default), searches the full 360-degree yaw range for any project orientation.
        /// When true, narrows the global search to [InitialYawHintDegrees - YawSearchHalfWindowDegrees, +HalfWindow].
        /// </summary>
        public bool UseYawHint { get; set; } = false;
        public double InitialYawHintDegrees { get; set; } = 0.0;
        public double YawSearchHalfWindowDegrees { get; set; } = 45.0;

        public bool UseActiveElevationSlice { get; set; } = false;
        public double MinElevationFeet { get; set; } = -1000.0;
        public double MaxElevationFeet { get; set; } = 1000.0;

        public bool LockRelativeAlignment { get; set; } = true;
        public bool ProtectAnchorElements { get; set; } = true;
        public bool PinMovingAfterAlign { get; set; } = true;
    }

    public sealed class AlignmentQaReport
    {
        public AlignmentStatus Status { get; set; } = AlignmentStatus.Failed;
        public double ForwardOverlap { get; set; }
        public double ReverseOverlap { get; set; }
        public double BidirectionalOverlap => System.Math.Min(ForwardOverlap, ReverseOverlap);
        public double MedianResidualFeet { get; set; }
        public double P95ResidualFeet { get; set; }
        public double RmsResidualFeet { get; set; }
        public int AnchorSampleCount { get; set; }
        public int MovingSampleCount { get; set; }
        public int InlierCount { get; set; }
        public double? RunnerUpScoreRatio { get; set; }
        public double? RunnerUpYawDeltaDegrees { get; set; }
        public string Method { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public List<string> Warnings { get; } = new List<string>();
    }

    public sealed class AlignmentResult
    {
        public RigidYawTransform Transform { get; set; } = RigidYawTransform.Identity;
        public AlignmentQaReport QaReport { get; set; } = new AlignmentQaReport();
        public AlignmentDirection Direction { get; set; }
    }
}
