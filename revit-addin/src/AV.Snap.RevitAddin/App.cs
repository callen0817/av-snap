using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using AV.Snap.Revit.Core.Installation;
using AV.Snap.RevitAddin.Commands;

namespace AV.Snap.RevitAddin
{
    /// <summary>
    /// Native Revit 2024 to current (2024/2025/2026/2027+) application entry point for AV Snap.
    /// Shares the single "AV Tools" ribbon tab with NX Xplode (av-tools-xnf), AV Orch (av-tools-orcha),
    /// and any other AV Tools plugins. Creates "AV Tools" only if not already present.
    /// </summary>
    public sealed class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
            const string tabName = RevitManifestManager.SharedRibbonTabName; // "AV Tools"
            const string panelName = RevitManifestManager.SnapPanelName;     // "Snap"

            // 1. Reuse existing "AV Tools" ribbon tab if already created by another AV Tools plugin,
            //    or create it if AV Snap is the first AV Tools add-in loaded.
            try
            {
                application.CreateRibbonTab(tabName);
            }
            catch
            {
                // Tab already exists; seamlessly share it without creating a duplicate tab.
            }

            // 2. Locate or create the "Snap" panel on the shared "AV Tools" tab.
            RibbonPanel? panel = null;
            try
            {
                List<RibbonPanel> panels = application.GetRibbonPanels(tabName);
                if (panels != null)
                {
                    foreach (RibbonPanel existing in panels)
                    {
                        if (string.Equals(existing.Name, panelName, StringComparison.OrdinalIgnoreCase))
                        {
                            panel = existing;
                            break;
                        }
                    }
                }
            }
            catch
            {
                // Safe fallback across Revit API versions
            }

            panel ??= application.CreateRibbonPanel(tabName, panelName);

            string assemblyPath = Assembly.GetExecutingAssembly().Location;
            string assemblyDir = Path.GetDirectoryName(assemblyPath) ?? string.Empty;

            // 3. Add generic, two-way alignment buttons + Settings (preventing duplicates on reload)
            AddButtonIfMissing(
                panel,
                new PushButtonData(
                    "btn_AVSnap_ModelToCloud",
                    "Model to\nCloud",
                    assemblyPath,
                    typeof(CommandModelToCloud).FullName!)
                {
                    ToolTip = "Align one or more Revit links to a fixed point cloud while keeping selected links locked together.",
                    LongDescription = "Aligns selected Revit link models to one or more anchor point clouds without moving the point cloud. Supports automatic 360-degree alignment, control point pairs, manual transforms, and AV Snap .alignment.json import/export.",
                    LargeImage = LoadIcon(assemblyDir, "av_snap_model_to_cloud_32.png", "av_snap_32.png"),
                    Image = LoadIcon(assemblyDir, "av_snap_model_to_cloud_16.png", "av_snap_16.png")
                });

            AddButtonIfMissing(
                panel,
                new PushButtonData(
                    "btn_AVSnap_CloudToModel",
                    "Cloud to\nModel",
                    assemblyPath,
                    typeof(CommandCloudToModel).FullName!)
                {
                    ToolTip = "Align one or more point clouds to the host model or fixed Revit link(s).",
                    LongDescription = "Aligns selected point clouds to the fixed host model and/or Revit link models while preserving relative alignment among selected clouds. Supports automatic 360-degree alignment, control point pairs, manual transforms, and AV Snap .alignment.json import/export.",
                    LargeImage = LoadIcon(assemblyDir, "av_snap_cloud_to_model_32.png", "av_snap_32.png"),
                    Image = LoadIcon(assemblyDir, "av_snap_cloud_to_model_16.png", "av_snap_16.png")
                });

            AddButtonIfMissing(
                panel,
                new PushButtonData(
                    "btn_AVSnap_Settings",
                    "Snap\nSettings",
                    assemblyPath,
                    typeof(CommandSnapSettings).FullName!)
                {
                    ToolTip = "Configure default display units, alignment presets, Z elevation behavior, and pin preferences for AV Snap.",
                    LongDescription = "Sets generic user preferences applied across all Revit projects for AV Snap.",
                    LargeImage = LoadIcon(assemblyDir, "av_snap_settings_32.png", "av_snap_32.png"),
                    Image = LoadIcon(assemblyDir, "av_snap_settings_16.png", "av_snap_16.png")
                });

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;

        private static void AddButtonIfMissing(RibbonPanel panel, PushButtonData data)
        {
            foreach (RibbonItem item in panel.GetItems())
            {
                if (string.Equals(item.Name, data.Name, StringComparison.OrdinalIgnoreCase))
                    return;
            }
            panel.AddItem(data);
        }

        internal static BitmapImage? LoadIcon(string assemblyDir, params string[] fileNames)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            string[] resources = asm.GetManifestResourceNames();

            foreach (string fileName in fileNames)
            {
                // 1. Embedded assembly resource
                foreach (string res in resources)
                {
                    if (res.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(res, fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            using (Stream? stream = asm.GetManifestResourceStream(res))
                            {
                                if (stream != null)
                                {
                                    var bmp = new BitmapImage();
                                    bmp.BeginInit();
                                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                                    bmp.StreamSource = stream;
                                    bmp.EndInit();
                                    bmp.Freeze();
                                    return bmp;
                                }
                            }
                        }
                        catch
                        {
                            // Fallback to file lookup
                        }
                    }
                }

                // 2. Adjacent Resources/ or assembly directory file
                string[] paths =
                {
                    Path.Combine(assemblyDir, "Resources", fileName),
                    Path.Combine(assemblyDir, fileName)
                };

                foreach (string path in paths)
                {
                    if (!File.Exists(path)) continue;
                    try
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.UriSource = new Uri(path, UriKind.Absolute);
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.EndInit();
                        bmp.Freeze();
                        return bmp;
                    }
                    catch
                    {
                        // Try next candidate
                    }
                }
            }

            return null;
        }
    }
}
