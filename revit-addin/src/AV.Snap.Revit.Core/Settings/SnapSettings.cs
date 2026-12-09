using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using AV.Snap.Revit.Core.Models;
using AV.Snap.Revit.Core.Serialization;

namespace AV.Snap.Revit.Core.Settings
{
    /// <summary>
    /// Generic, user-level preferences for AV Snap in Revit.
    /// Never stores project-specific coordinates, angles, link names, or file paths.
    /// </summary>
    public sealed class SnapSettings
    {
        public DisplayUnitSystem DisplayUnits { get; set; } = DisplayUnitSystem.AutoFromRevit;
        public AlignmentPreset DefaultPreset { get; set; } = AlignmentPreset.Balanced;
        public ZAlignmentMode DefaultZMode { get; set; } = ZAlignmentMode.AutoFitZ;
        public bool DefaultLockRelativeAlignment { get; set; } = true;
        public bool DefaultProtectAnchorElements { get; set; } = true;
        public bool DefaultPinMovingAfterAlign { get; set; } = true;
        public bool DefaultUseActiveSectionBox { get; set; } = false;
        public int MaxPointCloudSamples { get; set; } = 60000;
        public int MaxModelSamples { get; set; } = 50000;
        public string DesktopStudioExecutablePath { get; set; } = string.Empty;

        public static string DefaultSettingsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Artificial Vision",
            "AV Snap",
            "revit-settings.json");

        public AlignmentOptions CreateDefaultOptions(AlignmentDirection direction) => new AlignmentOptions
        {
            Direction = direction,
            Preset = DefaultPreset,
            ZMode = DefaultZMode,
            UseYawHint = false,
            InitialYawHintDegrees = 0.0,
            YawSearchHalfWindowDegrees = 45.0,
            UseActiveElevationSlice = false,
            LockRelativeAlignment = DefaultLockRelativeAlignment,
            ProtectAnchorElements = DefaultProtectAnchorElements,
            PinMovingAfterAlign = DefaultPinMovingAfterAlign
        };

        public static SnapSettings Load(string? path = null)
        {
            string target = path ?? DefaultSettingsPath;
            if (!File.Exists(target)) return new SnapSettings();

            try
            {
                string json = File.ReadAllText(target);
                return Deserialize(json);
            }
            catch
            {
                return new SnapSettings();
            }
        }

        public void Save(string? path = null)
        {
            string target = path ?? DefaultSettingsPath;
            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(target, Serialize());
        }

        public string Serialize()
        {
            var dict = new Dictionary<string, object?>
            {
                ["display_units"] = DisplayUnits.ToString(),
                ["default_preset"] = DefaultPreset.ToString(),
                ["default_z_mode"] = DefaultZMode.ToString(),
                ["lock_relative_alignment"] = DefaultLockRelativeAlignment,
                ["protect_anchor_elements"] = DefaultProtectAnchorElements,
                ["pin_moving_after_align"] = DefaultPinMovingAfterAlign,
                ["use_active_section_box"] = DefaultUseActiveSectionBox,
                ["max_point_cloud_samples"] = MaxPointCloudSamples,
                ["max_model_samples"] = MaxModelSamples,
                ["desktop_studio_path"] = DesktopStudioExecutablePath ?? string.Empty
            };
            return SimpleJson.Serialize(dict, indented: true);
        }

        public static SnapSettings Deserialize(string json)
        {
            var settings = new SnapSettings();
            object? parsed = SimpleJson.Parse(json);
            if (!(parsed is Dictionary<string, object?> dict))
                return settings;

            if (dict.TryGetValue("display_units", out object? u) && u is string us &&
                Enum.TryParse(us, true, out DisplayUnitSystem parsedUnits))
                settings.DisplayUnits = parsedUnits;

            if (dict.TryGetValue("default_preset", out object? p) && p is string ps &&
                Enum.TryParse(ps, true, out AlignmentPreset parsedPreset))
                settings.DefaultPreset = parsedPreset;

            if (dict.TryGetValue("default_z_mode", out object? z) && z is string zs &&
                Enum.TryParse(zs, true, out ZAlignmentMode parsedZ))
                settings.DefaultZMode = parsedZ;

            if (dict.TryGetValue("lock_relative_alignment", out object? lr) && lr is bool lrb)
                settings.DefaultLockRelativeAlignment = lrb;

            if (dict.TryGetValue("protect_anchor_elements", out object? pa) && pa is bool pab)
                settings.DefaultProtectAnchorElements = pab;

            if (dict.TryGetValue("pin_moving_after_align", out object? pm) && pm is bool pmb)
                settings.DefaultPinMovingAfterAlign = pmb;

            if (dict.TryGetValue("use_active_section_box", out object? sb) && sb is bool sbb)
                settings.DefaultUseActiveSectionBox = sbb;

            if (dict.TryGetValue("max_point_cloud_samples", out object? mpc) && mpc != null)
            {
                int val = Convert.ToInt32(mpc, CultureInfo.InvariantCulture);
                if (val >= 5000 && val <= 500000) settings.MaxPointCloudSamples = val;
            }

            if (dict.TryGetValue("max_model_samples", out object? mm) && mm != null)
            {
                int val = Convert.ToInt32(mm, CultureInfo.InvariantCulture);
                if (val >= 5000 && val <= 500000) settings.MaxModelSamples = val;
            }

            if (dict.TryGetValue("desktop_studio_path", out object? dsp) && dsp is string dsps)
                settings.DesktopStudioExecutablePath = dsps;

            return settings;
        }
    }
}
