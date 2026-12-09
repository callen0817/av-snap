using System;
using System.Collections.Generic;
using System.IO;
using AV.Snap.Revit.Core.Math;
using AV.Snap.Revit.Core.Models;

namespace AV.Snap.Revit.Core.Serialization
{
    public sealed class AlignmentReportDocument
    {
        public int SchemaVersion { get; set; } = 1;
        public string AnchorDescription { get; set; } = string.Empty;
        public string MovingDescription { get; set; } = string.Empty;
        public AlignmentDirection Direction { get; set; } = AlignmentDirection.ModelToPointCloud;
        public RigidYawTransform Transform { get; set; } = RigidYawTransform.Identity;
        public AlignmentQaReport QaReport { get; set; } = new AlignmentQaReport();
        public bool Approved { get; set; }
        public string ApprovalNote { get; set; } = string.Empty;
    }

    /// <summary>
    /// Reads and writes AV Snap .alignment.json reports (schema v1, 4x4 rigid matrix in SI metres),
    /// ensuring seamless interoperability between the AV Snap Desktop Studio and the Revit Add-in.
    /// </summary>
    public static class AlignmentReportSerializer
    {
        public static string Serialize(AlignmentReportDocument reportDoc)
        {
            if (reportDoc == null) throw new ArgumentNullException(nameof(reportDoc));

            double[,] m = reportDoc.Transform.ToMatrix4x4Metres();
            var matrixRows = new List<object?>(4);
            for (int r = 0; r < 4; r++)
            {
                matrixRows.Add(new List<object?> { m[r, 0], m[r, 1], m[r, 2], m[r, 3] });
            }

            var qaDict = new Dictionary<string, object?>
            {
                ["status"] = reportDoc.QaReport.Status.ToString(),
                ["method"] = reportDoc.QaReport.Method,
                ["forward_overlap"] = reportDoc.QaReport.ForwardOverlap,
                ["reverse_overlap"] = reportDoc.QaReport.ReverseOverlap,
                ["bidirectional_overlap"] = reportDoc.QaReport.BidirectionalOverlap,
                ["median_residual_m"] = UnitConverter.FeetToMetres(reportDoc.QaReport.MedianResidualFeet),
                ["p95_residual_m"] = UnitConverter.FeetToMetres(reportDoc.QaReport.P95ResidualFeet),
                ["rms_residual_m"] = UnitConverter.FeetToMetres(reportDoc.QaReport.RmsResidualFeet),
                ["anchor_samples"] = reportDoc.QaReport.AnchorSampleCount,
                ["moving_samples"] = reportDoc.QaReport.MovingSampleCount,
                ["inliers"] = reportDoc.QaReport.InlierCount,
                ["summary"] = reportDoc.QaReport.Summary
            };

            var root = new Dictionary<string, object?>
            {
                ["schema_version"] = reportDoc.SchemaVersion,
                ["source_tool"] = "AV Snap Revit Add-in",
                ["direction"] = reportDoc.Direction.ToString(),
                ["anchor"] = reportDoc.AnchorDescription,
                ["moving"] = reportDoc.MovingDescription,
                ["matrix"] = matrixRows,
                ["yaw_degrees_ccw"] = reportDoc.Transform.YawDegrees,
                ["coordinate_frame"] = "local engineering coordinates",
                ["translation_units"] = "metres",
                ["report"] = qaDict,
                ["approved"] = reportDoc.Approved,
                ["approval_note"] = reportDoc.ApprovalNote
            };

            return SimpleJson.Serialize(root, indented: true);
        }

        public static AlignmentReportDocument Deserialize(string json, Vec3? pivotFeet = null)
        {
            object? parsed = SimpleJson.Parse(json);
            if (!(parsed is Dictionary<string, object?> root))
                throw new FormatException("Alignment report must be a JSON object.");

            if (!root.TryGetValue("matrix", out object? matrixObj) || !(matrixObj is List<object?> rows) || rows.Count != 4)
                throw new FormatException("Alignment report is missing a valid 4x4 'matrix' array.");

            var mat = new double[4, 4];
            for (int r = 0; r < 4; r++)
            {
                if (!(rows[r] is List<object?> cols) || cols.Count != 4)
                    throw new FormatException("Each row of 'matrix' must contain 4 numbers.");
                for (int c = 0; c < 4; c++)
                {
                    mat[r, c] = Convert.ToDouble(cols[c], System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            // Default translation units in AV Snap reports are SI metres; support explicit feet too.
            string units = GetString(root, "translation_units", "metres");
            if (string.Equals(units, "feet", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(units, "ft", StringComparison.OrdinalIgnoreCase))
            {
                mat[0, 3] *= RigidYawTransform.MetresPerFoot;
                mat[1, 3] *= RigidYawTransform.MetresPerFoot;
                mat[2, 3] *= RigidYawTransform.MetresPerFoot;
            }

            RigidYawTransform transform = RigidYawTransform.FromMatrix4x4Metres(mat, pivotFeet);

            var doc = new AlignmentReportDocument
            {
                SchemaVersion = (int)GetDouble(root, "schema_version", 1),
                AnchorDescription = GetString(root, "anchor", string.Empty),
                MovingDescription = GetString(root, "moving", string.Empty),
                Transform = transform,
                Approved = GetBool(root, "approved", false),
                ApprovalNote = GetString(root, "approval_note", string.Empty)
            };

            string dirStr = GetString(root, "direction", string.Empty);
            if (Enum.TryParse(dirStr, true, out AlignmentDirection parsedDir))
                doc.Direction = parsedDir;

            var qa = new AlignmentQaReport
            {
                Method = "Imported .alignment.json",
                Status = doc.Approved ? AlignmentStatus.Validated : AlignmentStatus.NeedsReview
            };

            if (root.TryGetValue("report", out object? repObj) && repObj is Dictionary<string, object?> repDict)
            {
                string statusStr = GetString(repDict, "status", string.Empty);
                if (statusStr.IndexOf("Validated", StringComparison.OrdinalIgnoreCase) >= 0)
                    qa.Status = AlignmentStatus.Validated;
                else if (statusStr.IndexOf("Failed", StringComparison.OrdinalIgnoreCase) >= 0)
                    qa.Status = AlignmentStatus.Failed;
                else if (!string.IsNullOrEmpty(statusStr))
                    qa.Status = AlignmentStatus.NeedsReview;

                qa.ForwardOverlap = GetDouble(repDict, "forward_overlap", GetDouble(repDict, "overlap", 0.0));
                qa.ReverseOverlap = GetDouble(repDict, "reverse_overlap", qa.ForwardOverlap);
                qa.MedianResidualFeet = UnitConverter.MetresToFeet(GetDouble(repDict, "median_residual_m", 0.0));
                qa.P95ResidualFeet = UnitConverter.MetresToFeet(GetDouble(repDict, "p95_residual_m", 0.0));
                qa.RmsResidualFeet = UnitConverter.MetresToFeet(GetDouble(repDict, "rms_residual_m", 0.0));
                qa.Summary = GetString(repDict, "summary", string.Empty);
            }

            if (transform.ProjectedTiltDegrees > 0.05)
            {
                qa.Status = AlignmentStatus.NeedsReview;
                qa.Warnings.Add(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "Imported 3D matrix contained {0:F2}° of out-of-plumb roll/pitch tilt, which was projected to Revit's plumb Z-axis yaw.",
                    transform.ProjectedTiltDegrees));
            }

            if (string.IsNullOrEmpty(qa.Summary))
            {
                qa.Summary = string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "Imported transform | Yaw: {0:F3}° CCW | Origin Δ: ({1}, {2}, {3})",
                    transform.YawDegrees,
                    UnitConverter.FormatDualLength(transform.OriginTranslationFeet.X),
                    UnitConverter.FormatDualLength(transform.OriginTranslationFeet.Y),
                    UnitConverter.FormatDualLength(transform.OriginTranslationFeet.Z));
            }

            doc.QaReport = qa;
            return doc;
        }

        public static void SaveToFile(string filePath, AlignmentReportDocument reportDoc)
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(filePath, Serialize(reportDoc));
        }

        public static AlignmentReportDocument LoadFromFile(string filePath, Vec3? pivotFeet = null)
        {
            string json = File.ReadAllText(filePath);
            return Deserialize(json, pivotFeet);
        }

        private static string GetString(Dictionary<string, object?> dict, string key, string fallback) =>
            dict.TryGetValue(key, out object? v) && v is string s ? s : fallback;

        private static bool GetBool(Dictionary<string, object?> dict, string key, bool fallback) =>
            dict.TryGetValue(key, out object? v) && v is bool b ? b : fallback;

        private static double GetDouble(Dictionary<string, object?> dict, string key, double fallback) =>
            dict.TryGetValue(key, out object? v) && v != null
                ? Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture)
                : fallback;
    }
}
