using System;
using System.Globalization;
using System.Windows;
using AV.Snap.Revit.Core.Models;
using AV.Snap.Revit.Core.Settings;
using Microsoft.Win32;

namespace AV.Snap.RevitAddin.UI
{
    public partial class SnapSettingsWindow : Window
    {
        public SnapSettings Settings { get; private set; }

        public SnapSettingsWindow(SnapSettings currentSettings)
        {
            InitializeComponent();
            Settings = currentSettings ?? new SnapSettings();

            UnitsCombo.ItemsSource = Enum.GetValues(typeof(DisplayUnitSystem));
            PresetCombo.ItemsSource = Enum.GetValues(typeof(AlignmentPreset));
            ZModeCombo.ItemsSource = Enum.GetValues(typeof(ZAlignmentMode));

            PopulateControls(Settings);
        }

        private void PopulateControls(SnapSettings s)
        {
            UnitsCombo.SelectedItem = s.DisplayUnits;
            PresetCombo.SelectedItem = s.DefaultPreset;
            ZModeCombo.SelectedItem = s.DefaultZMode;
            MaxCloudSamplesBox.Text = s.MaxPointCloudSamples.ToString(CultureInfo.InvariantCulture);
            MaxModelSamplesBox.Text = s.MaxModelSamples.ToString(CultureInfo.InvariantCulture);
            LockRelativeCheck.IsChecked = s.DefaultLockRelativeAlignment;
            ProtectAnchorCheck.IsChecked = s.DefaultProtectAnchorElements;
            PinMovingAfterCheck.IsChecked = s.DefaultPinMovingAfterAlign;
            UseSectionBoxCheck.IsChecked = s.DefaultUseActiveSectionBox;
            StudioPathBox.Text = s.DesktopStudioExecutablePath ?? string.Empty;
        }

        private void BrowseStudio_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select AV Snap Desktop Studio Executable",
                Filter = "Executable (*.exe)|*.exe|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) == true)
            {
                StudioPathBox.Text = dlg.FileName;
            }
        }

        private void ResetDefaults_Click(object sender, RoutedEventArgs e)
        {
            PopulateControls(new SnapSettings());
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(MaxCloudSamplesBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxCloud) ||
                maxCloud < 5000 || maxCloud > 500000)
            {
                MessageBox.Show(this, "Max Point Cloud Samples must be an integer between 5,000 and 500,000.", "AV Snap Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!int.TryParse(MaxModelSamplesBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxModel) ||
                maxModel < 5000 || maxModel > 500000)
            {
                MessageBox.Show(this, "Max Model Surface Samples must be an integer between 5,000 and 500,000.", "AV Snap Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Settings = new SnapSettings
            {
                DisplayUnits = UnitsCombo.SelectedItem is DisplayUnitSystem u ? u : DisplayUnitSystem.AutoFromRevit,
                DefaultPreset = PresetCombo.SelectedItem is AlignmentPreset p ? p : AlignmentPreset.Balanced,
                DefaultZMode = ZModeCombo.SelectedItem is ZAlignmentMode z ? z : ZAlignmentMode.AutoFitZ,
                DefaultLockRelativeAlignment = LockRelativeCheck.IsChecked == true,
                DefaultProtectAnchorElements = ProtectAnchorCheck.IsChecked == true,
                DefaultPinMovingAfterAlign = PinMovingAfterCheck.IsChecked == true,
                DefaultUseActiveSectionBox = UseSectionBoxCheck.IsChecked == true,
                MaxPointCloudSamples = maxCloud,
                MaxModelSamples = maxModel,
                DesktopStudioExecutablePath = (StudioPathBox.Text ?? string.Empty).Trim()
            };

            Settings.Save();
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
