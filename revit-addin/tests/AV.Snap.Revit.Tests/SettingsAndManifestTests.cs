using System;
using System.IO;
using AV.Snap.Revit.Core.Installation;
using AV.Snap.Revit.Core.Models;
using AV.Snap.Revit.Core.Settings;
using Xunit;

namespace AV.Snap.Revit.Tests
{
    public sealed class SettingsAndManifestTests
    {
        [Theory]
        [InlineData(2023, null)]
        [InlineData(2024, "net48")]
        [InlineData(2025, "net8.0-windows")]
        [InlineData(2026, "net8.0-windows")]
        [InlineData(2027, "net10.0-windows")]
        [InlineData(2028, "net10.0-windows")]
        public void TargetFrameworkMapping_SupportsRevit2024ToCurrent(int year, string? expectedTfm)
        {
            Assert.Equal(expectedTfm, RevitManifestManager.GetTargetFrameworkForRevitYear(year));
        }

        [Fact]
        public void InstallOrUpdate_SharesExistingAvToolsAndRemovesLegacyAvSnapRibbons()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "avsnap_test_" + Guid.NewGuid().ToString("N"));
            try
            {
                string addinsRoot = Path.Combine(tempRoot, "RevitAddins");
                string binsRoot = Path.Combine(tempRoot, "Bins");
                string pyRevitRoot = Path.Combine(tempRoot, "pyRevitExtensions");

                // Simulate built binaries for Revit 2024, 2025-2026, and 2027+
                foreach (string tfm in new[] { "net48", "net8.0-windows", "net10.0-windows" })
                {
                    string dir = Path.Combine(binsRoot, tfm);
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "AVTools_Snap.dll"), "placeholder");
                }

                // Simulate Revit 2023 (unsupported), 2024, 2025, 2026, 2027 folders
                foreach (int year in new[] { 2023, 2024, 2025, 2026, 2027 })
                {
                    Directory.CreateDirectory(Path.Combine(addinsRoot, year.ToString()));
                }

                // Existing AV Tools add-ins (NX Xplode & AV Orch) MUST be preserved
                string nxXplodeManifest = Path.Combine(addinsRoot, "2024", "AVTools.addin");
                string avOrchManifest = Path.Combine(addinsRoot, "2027", "AVTools_OrchDock.addin");
                File.WriteAllText(nxXplodeManifest, "<RevitAddIns/>");
                File.WriteAllText(avOrchManifest, "<RevitAddIns/>");

                // Legacy standalone AV Snap ribbon manifests & pyRevit extensions MUST be removed
                string legacy2024 = Path.Combine(addinsRoot, "2024", "AVSnap.addin");
                string legacy2027 = Path.Combine(addinsRoot, "2027", "AV_Snap_Revit.addin");
                File.WriteAllText(legacy2024, "<RevitAddIns/>");
                File.WriteAllText(legacy2027, "<RevitAddIns/>");

                string legacyPyExt = Path.Combine(pyRevitRoot, "AV Snap.extension", "AV Snap.tab");
                Directory.CreateDirectory(legacyPyExt);
                string sharedPyTab = Path.Combine(pyRevitRoot, "AV Tools.extension", "AV Tools.tab", "Family.panel");
                Directory.CreateDirectory(sharedPyTab);
                string legacyTabInsideShared = Path.Combine(pyRevitRoot, "AV Tools.extension", "AV Snap.tab");
                Directory.CreateDirectory(legacyTabInsideShared);

                RibbonInstallSummary summary = RevitManifestManager.InstallOrUpdate(addinsRoot, binsRoot, pyRevitRoot);

                Assert.True(summary.SharedAvToolsAlreadyPresent);
                Assert.Equal(new[] { 2024, 2025, 2026, 2027 }, summary.RegisteredRevitYears);

                // Verify Revit 2023 was NOT touched, while 2024-2027 got exact matching TFM manifests
                Assert.False(File.Exists(Path.Combine(addinsRoot, "2023", "AVTools_Snap.addin")));
                Assert.Contains("net48", File.ReadAllText(Path.Combine(addinsRoot, "2024", "AVTools_Snap.addin")));
                Assert.Contains("net8.0-windows", File.ReadAllText(Path.Combine(addinsRoot, "2025", "AVTools_Snap.addin")));
                Assert.Contains("net8.0-windows", File.ReadAllText(Path.Combine(addinsRoot, "2026", "AVTools_Snap.addin")));
                Assert.Contains("net10.0-windows", File.ReadAllText(Path.Combine(addinsRoot, "2027", "AVTools_Snap.addin")));

                // Existing AV Tools preserved!
                Assert.True(File.Exists(nxXplodeManifest));
                Assert.True(File.Exists(avOrchManifest));
                Assert.True(Directory.Exists(sharedPyTab));

                // Legacy AV Snap ribbons completely removed!
                Assert.False(File.Exists(legacy2024));
                Assert.False(File.Exists(legacy2027));
                Assert.False(Directory.Exists(Path.Combine(pyRevitRoot, "AV Snap.extension")));
                Assert.False(Directory.Exists(legacyTabInsideShared));
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
        }

        [Fact]
        public void SnapSettings_AreGenericAndRoundTripCleanly()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), "avsnap_settings_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var defaults = new SnapSettings();
                Assert.Equal(DisplayUnitSystem.AutoFromRevit, defaults.DisplayUnits);
                Assert.Equal(AlignmentPreset.Balanced, defaults.DefaultPreset);
                Assert.Equal(ZAlignmentMode.AutoFitZ, defaults.DefaultZMode);
                Assert.True(defaults.DefaultLockRelativeAlignment);
                Assert.True(defaults.DefaultProtectAnchorElements);

                AlignmentOptions opts = defaults.CreateDefaultOptions(AlignmentDirection.ModelToPointCloud);
                Assert.False(opts.UseYawHint);
                Assert.Equal(0.0, opts.InitialYawHintDegrees);

                defaults.DisplayUnits = DisplayUnitSystem.Metres;
                defaults.DefaultPreset = AlignmentPreset.Quality;
                defaults.DefaultZMode = ZAlignmentMode.LockZ;
                defaults.MaxPointCloudSamples = 90000;
                defaults.Save(tempFile);

                SnapSettings loaded = SnapSettings.Load(tempFile);
                Assert.Equal(DisplayUnitSystem.Metres, loaded.DisplayUnits);
                Assert.Equal(AlignmentPreset.Quality, loaded.DefaultPreset);
                Assert.Equal(ZAlignmentMode.LockZ, loaded.DefaultZMode);
                Assert.Equal(90000, loaded.MaxPointCloudSamples);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }
    }
}
