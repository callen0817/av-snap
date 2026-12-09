using System;
using System.Collections.Generic;
using System.IO;

namespace AV.Snap.Revit.Core.Installation
{
    public sealed class RibbonInstallSummary
    {
        public bool SharedAvToolsAlreadyPresent { get; set; }
        public List<int> RegisteredRevitYears { get; } = new List<int>();
        public List<string> RemovedLegacyPaths { get; } = new List<string>();
    }

    /// <summary>
    /// Manages AV Tools - AV Snap Revit add-in manifest registration (Revit 2024 to current)
    /// and cleans up any legacy standalone "AV Snap" ribbon manifests/extensions while
    /// preserving all other AV Tools plugins (e.g. NX Xplode, AV Orch).
    /// </summary>
    public static class RevitManifestManager
    {
        public const int MinimumSupportedRevitYear = 2024;
        public const string SharedRibbonTabName = "AV Tools";
        public const string SnapPanelName = "Snap";
        public const string ManifestFileName = "AVTools_Snap.addin";
        public const string AddInGuid = "B4E7F2A1-6C93-4D58-8E12-7A3B9C4D5E21";
        public const string FullClassName = "AV.Snap.RevitAddin.App";
        public const string VendorId = "AVTL";
        public const string VendorDescription = "Artificial Vision, Inc. - AV Tools";

        private static readonly string[] LegacyManifestPrefixes =
        {
            "AVSnap",
            "AV_Snap",
            "AV-Snap"
        };

        private static readonly string[] LegacyPyRevitExtensions =
        {
            "AV Snap.extension",
            "AVSnap.extension",
            "AV_Snap.extension",
            "AV-Snap.extension"
        };

        /// <summary>
        /// Maps a Revit major release year (2024+) to the matching compiled target framework folder.
        /// Revit 2024 uses .NET Framework 4.8; Revit 2025-2026 use .NET 8; Revit 2027+ use .NET 10.
        /// </summary>
        public static string? GetTargetFrameworkForRevitYear(int revitYear)
        {
            if (revitYear < MinimumSupportedRevitYear)
                return null;
            if (revitYear == 2024)
                return "net48";
            if (revitYear <= 2026)
                return "net8.0-windows";
            return "net10.0-windows";
        }

        public static string BuildManifestXml(string assemblyPath)
        {
            if (string.IsNullOrWhiteSpace(assemblyPath))
                throw new ArgumentException("Assembly path is required.", nameof(assemblyPath));

            string escapedPath = assemblyPath
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;");

            return string.Join(Environment.NewLine, new[]
            {
                "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"no\"?>",
                "<RevitAddIns>",
                "  <AddIn Type=\"Application\">",
                "    <Name>AV Tools - AV Snap</Name>",
                $"    <Assembly>{escapedPath}</Assembly>",
                $"    <AddInId>{AddInGuid}</AddInId>",
                $"    <FullClassName>{FullClassName}</FullClassName>",
                $"    <VendorId>{VendorId}</VendorId>",
                $"    <VendorDescription>{VendorDescription}</VendorDescription>",
                "  </AddIn>",
                "</RevitAddIns>",
                string.Empty
            });
        }

        /// <summary>
        /// Determines whether a file name is a legacy standalone AV Snap manifest that should be removed.
        /// Strictly never matches AVTools.addin (NX Xplode), AVTools_OrchDock.addin (AV Orch), or AVTools_Snap.addin.
        /// </summary>
        public static bool IsLegacyStandaloneAvSnapManifest(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;
            if (!fileName.EndsWith(".addin", StringComparison.OrdinalIgnoreCase)) return false;
            if (fileName.StartsWith("AVTools", StringComparison.OrdinalIgnoreCase)) return false;

            foreach (string prefix in LegacyManifestPrefixes)
            {
                if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Registers AVTools_Snap.addin for all supported Revit versions (2024+) found under
        /// <paramref name="revitAddinsRoot"/> and removes legacy standalone AV Snap ribbons.
        /// </summary>
        public static RibbonInstallSummary InstallOrUpdate(
            string revitAddinsRoot,
            string binariesBaseDirectory,
            string? pyRevitExtensionsRoot = null,
            IEnumerable<int>? additionalRevitYears = null)
        {
            var summary = new RibbonInstallSummary();
            var years = new SortedSet<int>();

            if (Directory.Exists(revitAddinsRoot))
            {
                foreach (string dir in Directory.GetDirectories(revitAddinsRoot))
                {
                    string name = Path.GetFileName(dir);
                    if (int.TryParse(name, out int year) && year >= MinimumSupportedRevitYear)
                    {
                        years.Add(year);
                    }
                }
            }

            if (additionalRevitYears != null)
            {
                foreach (int y in additionalRevitYears)
                {
                    if (y >= MinimumSupportedRevitYear)
                        years.Add(y);
                }
            }

            // Detect whether other AV Tools plugins (NX Xplode, AV Orch, or AV Tools.extension) are already installed
            summary.SharedAvToolsAlreadyPresent = DetectExistingAvTools(revitAddinsRoot, pyRevitExtensionsRoot);

            // Remove legacy standalone pyRevit "AV Snap" extensions / tabs if present
            if (!string.IsNullOrEmpty(pyRevitExtensionsRoot) && Directory.Exists(pyRevitExtensionsRoot))
            {
                foreach (string legacyExt in LegacyPyRevitExtensions)
                {
                    string candidate = Path.Combine(pyRevitExtensionsRoot, legacyExt);
                    if (Directory.Exists(candidate))
                    {
                        Directory.Delete(candidate, recursive: true);
                        summary.RemovedLegacyPaths.Add(candidate);
                    }
                }

                string legacyTabInsideAvTools = Path.Combine(pyRevitExtensionsRoot, "AV Tools.extension", "AV Snap.tab");
                if (Directory.Exists(legacyTabInsideAvTools))
                {
                    Directory.Delete(legacyTabInsideAvTools, recursive: true);
                    summary.RemovedLegacyPaths.Add(legacyTabInsideAvTools);
                }
            }

            foreach (int year in years)
            {
                string? tfm = GetTargetFrameworkForRevitYear(year);
                if (tfm == null) continue;

                string yearDir = Path.Combine(revitAddinsRoot, year.ToString());
                Directory.CreateDirectory(yearDir);

                // Clean any legacy standalone AV Snap .addin files in this year folder
                foreach (string file in Directory.GetFiles(yearDir, "*.addin"))
                {
                    string fileName = Path.GetFileName(file);
                    if (IsLegacyStandaloneAvSnapManifest(fileName))
                    {
                        File.Delete(file);
                        summary.RemovedLegacyPaths.Add(file);
                    }
                }

                string dllPath = Path.Combine(binariesBaseDirectory, tfm, "AVTools_Snap.dll");
                if (!File.Exists(dllPath))
                    continue;

                string manifestPath = Path.Combine(yearDir, ManifestFileName);
                File.WriteAllText(manifestPath, BuildManifestXml(dllPath));
                summary.RegisteredRevitYears.Add(year);
            }

            return summary;
        }

        public static bool DetectExistingAvTools(string revitAddinsRoot, string? pyRevitExtensionsRoot = null)
        {
            if (Directory.Exists(revitAddinsRoot))
            {
                foreach (string dir in Directory.GetDirectories(revitAddinsRoot))
                {
                    foreach (string file in Directory.GetFiles(dir, "*.addin"))
                    {
                        string name = Path.GetFileName(file);
                        if (string.Equals(name, ManifestFileName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (name.StartsWith("AVTools", StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }

            if (!string.IsNullOrEmpty(pyRevitExtensionsRoot))
            {
                string avToolsTab = Path.Combine(pyRevitExtensionsRoot, "AV Tools.extension", "AV Tools.tab");
                if (Directory.Exists(avToolsTab))
                    return true;
            }

            return false;
        }
    }
}
