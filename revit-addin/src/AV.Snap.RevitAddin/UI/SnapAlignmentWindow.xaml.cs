using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AV.Snap.Revit.Core.Engine;
using AV.Snap.Revit.Core.Math;
using AV.Snap.Revit.Core.Models;
using AV.Snap.Revit.Core.Serialization;
using AV.Snap.Revit.Core.Settings;
using AV.Snap.RevitAddin.Services;
using Microsoft.Win32;

namespace AV.Snap.RevitAddin.UI
{
    public enum SnapDialogAction
    {
        None = 0,
        PickControlPointPair = 1
    }

    public sealed class SnapSessionState
    {
        public AlignmentDirection Direction { get; set; } = AlignmentDirection.ModelToPointCloud;
        public int SelectedTabIndex { get; set; }
        public List<DocumentElementItem> PointClouds { get; set; } = new List<DocumentElementItem>();
        public List<DocumentElementItem> RevitLinks { get; set; } = new List<DocumentElementItem>();
        public bool IncludeHostModelAsAnchor { get; set; }
        public List<ControlPointPair> ControlPointPairs { get; } = new List<ControlPointPair>();
        public AlignmentResult? PendingResult { get; set; }
    }

    public sealed class ControlPointRowVm
    {
        public string Label { get; set; } = string.Empty;
        public double MovingX { get; set; }
        public double MovingY { get; set; }
        public double MovingZ { get; set; }
        public double AnchorX { get; set; }
        public double AnchorY { get; set; }
        public double AnchorZ { get; set; }
        public string ResidualDisplay { get; set; } = "—";
    }

    public partial class SnapAlignmentWindow : Window
    {
        private readonly UIDocument _uidoc;
        private readonly Document _doc;
        private readonly SnapSettings _settings;
        private readonly SnapSessionState _session;
        private readonly DisplayUnitSystem _displayUnits;
        private readonly ObservableCollection<ControlPointRowVm> _pairRows = new ObservableCollection<ControlPointRowVm>();
        private bool _isInitializing = true;

        public SnapDialogAction RequestedAction { get; private set; } = SnapDialogAction.None;

        public SnapAlignmentWindow(UIDocument uidoc, SnapSettings settings, SnapSessionState session)
        {
            InitializeComponent();
            _uidoc = uidoc ?? throw new ArgumentNullException(nameof(uidoc));
            _doc = uidoc.Document;
            _settings = settings ?? new SnapSettings();
            _session = session ?? new SnapSessionState();
            _displayUnits = RevitGeometryExtractor.ResolveDisplayUnits(_doc, _settings.DisplayUnits);

            DocumentTitleText.Text = string.IsNullOrWhiteSpace(_doc.Title) ? " — Active Project" : $" — {_doc.Title}";
            string unitSuffix = UnitConverter.UnitSuffix(_displayUnits);
            UnitsIndicatorText.Text = $"Display Units: {unitSuffix}";

            AutoManualZLabel.Text = $"Manual ΔZ Offset ({unitSuffix})";
            MinElevLabel.Text = $"Min Z ({unitSuffix})";
            MaxElevLabel.Text = $"Max Z ({unitSuffix})";
            ManualDxLabel.Text = $"Translation ΔX ({unitSuffix})";
            ManualDyLabel.Text = $"Translation ΔY ({unitSuffix})";
            ManualDzLabel.Text = $"Translation ΔZ ({unitSuffix})";

            AutoPresetCombo.ItemsSource = Enum.GetValues(typeof(AlignmentPreset));
            AutoPresetCombo.SelectedItem = _settings.DefaultPreset;

            AutoZModeCombo.ItemsSource = Enum.GetValues(typeof(ZAlignmentMode));
            AutoZModeCombo.SelectedItem = _settings.DefaultZMode;

            ControlPointsZModeCombo.ItemsSource = Enum.GetValues(typeof(ZAlignmentMode));
            ControlPointsZModeCombo.SelectedItem = _settings.DefaultZMode;

            ManualPivotCombo.ItemsSource = new[] { "Shared Moving Centroid", "Project Internal Origin (0,0,0)" };
            ManualPivotCombo.SelectedIndex = 0;

            PointCloudsListBox.ItemsSource = _session.PointClouds;
            RevitLinksListBox.ItemsSource = _session.RevitLinks;
            IncludeHostModelCheck.IsChecked = _session.IncludeHostModelAsAnchor;

            LockRelativeCheck.IsChecked = _settings.DefaultLockRelativeAlignment;
            ProtectAnchorCheck.IsChecked = _settings.DefaultProtectAnchorElements;
            PinMovingAfterCheck.IsChecked = _settings.DefaultPinMovingAfterAlign;
            UseSectionBoxCheck.IsChecked = _settings.DefaultUseActiveSectionBox;

            DirModelToCloudRadio.IsChecked = _session.Direction == AlignmentDirection.ModelToPointCloud;
            DirCloudToModelRadio.IsChecked = _session.Direction == AlignmentDirection.PointCloudToModel;

            MethodTabs.SelectedIndex = _session.SelectedTabIndex;
            ControlPointsGrid.ItemsSource = _pairRows;
            LoadPairsIntoGrid();

            _isInitializing = false;
            UpdateDirectionVisuals();
            UpdateOptionStates();
            UpdateUndoButtonState();

            if (_session.PendingResult != null)
            {
                DisplayPreviewResult(_session.PendingResult);
            }
            else if (_session.ControlPointPairs.Count >= 2 && _session.SelectedTabIndex == 1)
            {
                SolveControlPointsInternal(showErrors: false);
            }
        }

        private AlignmentDirection CurrentDirection =>
            DirCloudToModelRadio.IsChecked == true
                ? AlignmentDirection.PointCloudToModel
                : AlignmentDirection.ModelToPointCloud;

        private void DirectionRadio_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            _session.Direction = CurrentDirection;
            _session.PendingResult = null;
            ApplyButton.IsEnabled = false;
            UpdateDirectionVisuals();
            QaSummaryText.Text = "Direction changed. Compute or preview alignment before applying.";
            TransformDetailsText.Text = string.Empty;
            SetStatusBadge("READY", "#2A2D36", "#E5C983");
        }

        private void UpdateDirectionVisuals()
        {
            if (CurrentDirection == AlignmentDirection.ModelToPointCloud)
            {
                CloudRoleBadge.Text = "ANCHOR (FIXED — WILL NOT MOVE)";
                CloudRoleBadge.Foreground = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString("#88D498"));
                ModelRoleBadge.Text = "MOVING (LOCKED TOGETHER)";
                ModelRoleBadge.Foreground = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString("#E5C983"));
                IncludeHostModelCheck.IsEnabled = false;
                IncludeHostModelCheck.IsChecked = false;
                DirectionSubtitleText.Text = "Model → Point Cloud: Selected Revit Link(s) move together as one rigid group onto fixed Point Cloud(s).";
            }
            else
            {
                CloudRoleBadge.Text = "MOVING (LOCKED TOGETHER)";
                CloudRoleBadge.Foreground = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString("#E5C983"));
                ModelRoleBadge.Text = "ANCHOR (FIXED — WILL NOT MOVE)";
                ModelRoleBadge.Foreground = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString("#88D498"));
                IncludeHostModelCheck.IsEnabled = true;
                DirectionSubtitleText.Text = "Point Cloud → Model: Selected Point Cloud(s) move together onto the fixed Host Model and/or Revit Link(s).";
            }
        }

        private void UpdateOptionStates()
        {
            bool manualZ = AutoZModeCombo.SelectedItem is ZAlignmentMode zm && zm == ZAlignmentMode.ManualZOffset;
            AutoManualZBox.IsEnabled = manualZ;
            AutoManualZLabel.Opacity = manualZ ? 1.0 : 0.45;

            bool yawHint = UseYawHintCheck.IsChecked == true;
            YawHintDegBox.IsEnabled = yawHint;
            YawHalfWindowBox.IsEnabled = yawHint;

            bool elevSlice = UseElevSliceCheck.IsChecked == true;
            MinElevBox.IsEnabled = elevSlice;
            MaxElevBox.IsEnabled = elevSlice;
        }

        private void AutoZModeCombo_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateOptionStates();
        private void YawHintCheck_Changed(object sender, RoutedEventArgs e) => UpdateOptionStates();
        private void ElevSliceCheck_Changed(object sender, RoutedEventArgs e) => UpdateOptionStates();

        private void SelectAllClouds_Click(object sender, RoutedEventArgs e)
        {
            foreach (var c in _session.PointClouds) c.IsSelected = true;
            PointCloudsListBox.Items.Refresh();
        }

        private void SelectNoClouds_Click(object sender, RoutedEventArgs e)
        {
            foreach (var c in _session.PointClouds) c.IsSelected = false;
            PointCloudsListBox.Items.Refresh();
        }

        private void SelectAllLinks_Click(object sender, RoutedEventArgs e)
        {
            foreach (var l in _session.RevitLinks.Where(x => x.IsLoaded)) l.IsSelected = true;
            RevitLinksListBox.Items.Refresh();
        }

        private void SelectNoLinks_Click(object sender, RoutedEventArgs e)
        {
            foreach (var l in _session.RevitLinks) l.IsSelected = false;
            RevitLinksListBox.Items.Refresh();
        }

        private bool TryValidateSelections(out List<ElementId> cloudIds, out List<ElementId> linkIds, out bool includeHost)
        {
            cloudIds = _session.PointClouds.Where(c => c.IsSelected).Select(c => c.ElementId).ToList();
            linkIds = _session.RevitLinks.Where(l => l.IsSelected && l.IsLoaded).Select(l => l.ElementId).ToList();
            includeHost = IncludeHostModelCheck.IsChecked == true && CurrentDirection == AlignmentDirection.PointCloudToModel;

            if (cloudIds.Count == 0)
            {
                MessageBox.Show(this, "Select at least one Point Cloud in the project.", "AV Snap", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (CurrentDirection == AlignmentDirection.ModelToPointCloud && linkIds.Count == 0)
            {
                MessageBox.Show(this, "Select at least one loaded Revit Link to move onto the Point Cloud.", "AV Snap", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (CurrentDirection == AlignmentDirection.PointCloudToModel && linkIds.Count == 0 && !includeHost)
            {
                MessageBox.Show(this, "Select at least one loaded Revit Link or check 'Include Host Model geometry' as the fixed anchor.", "AV Snap", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            return true;
        }

        private AlignmentOptions BuildAlignmentOptions(ZAlignmentMode zMode)
        {
            double manualZFeet = 0.0;
            if (zMode == ZAlignmentMode.ManualZOffset &&
                TryParseDouble(AutoManualZBox.Text, out double manualZDisplay))
            {
                manualZFeet = UnitConverter.FromDisplayUnitsToFeet(manualZDisplay, _displayUnits);
            }

            double yawHint = TryParseDouble(YawHintDegBox.Text, out double yh) ? yh : 0.0;
            double yawHalf = TryParseDouble(YawHalfWindowBox.Text, out double yw) ? yw : 45.0;
            double minElev = TryParseDouble(MinElevBox.Text, out double zMin)
                ? UnitConverter.FromDisplayUnitsToFeet(zMin, _displayUnits)
                : -1000.0;
            double maxElev = TryParseDouble(MaxElevBox.Text, out double zMax)
                ? UnitConverter.FromDisplayUnitsToFeet(zMax, _displayUnits)
                : 1000.0;

            return new AlignmentOptions
            {
                Direction = CurrentDirection,
                Preset = AutoPresetCombo.SelectedItem is AlignmentPreset p ? p : AlignmentPreset.Balanced,
                ZMode = zMode,
                ManualZOffsetFeet = manualZFeet,
                UseYawHint = UseYawHintCheck.IsChecked == true,
                InitialYawHintDegrees = yawHint,
                YawSearchHalfWindowDegrees = System.Math.Max(1.0, System.Math.Min(180.0, System.Math.Abs(yawHalf))),
                UseActiveElevationSlice = UseElevSliceCheck.IsChecked == true,
                MinElevationFeet = System.Math.Min(minElev, maxElev),
                MaxElevationFeet = System.Math.Max(minElev, maxElev),
                LockRelativeAlignment = LockRelativeCheck.IsChecked == true,
                ProtectAnchorElements = ProtectAnchorCheck.IsChecked == true,
                PinMovingAfterAlign = PinMovingAfterCheck.IsChecked == true
            };
        }

        private void ComputeAutoAlign_Click(object sender, RoutedEventArgs e)
        {
            if (!TryValidateSelections(out var cloudIds, out var linkIds, out bool includeHost))
                return;

            try
            {
                Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
                ZAlignmentMode zMode = AutoZModeCombo.SelectedItem is ZAlignmentMode zm ? zm : ZAlignmentMode.AutoFitZ;
                AlignmentOptions options = BuildAlignmentOptions(zMode);

                BoundingBoxXYZ? sectionCrop = UseSectionBoxCheck.IsChecked == true
                    ? RevitGeometryExtractor.GetActiveSectionBoxWorldBounds(_doc.ActiveView)
                    : null;

                List<PointSample> cloudSamples = RevitGeometryExtractor.SamplePointClouds(
                    _doc, cloudIds, _settings.MaxPointCloudSamples, sectionCrop);
                List<PointSample> modelSamples = RevitGeometryExtractor.SampleModelGeometry(
                    _doc, linkIds, includeHost, _settings.MaxModelSamples, sectionCrop);

                if (cloudSamples.Count < 10)
                {
                    MessageBox.Show(this, "Could not sample enough points from the selected Point Cloud(s). Verify the point cloud is loaded and visible.", "AV Snap", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (modelSamples.Count < 10)
                {
                    MessageBox.Show(this, "Could not sample enough 3D geometry from the selected Revit model/link(s).", "AV Snap", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                List<PointSample> anchorSamples = CurrentDirection == AlignmentDirection.ModelToPointCloud
                    ? cloudSamples
                    : modelSamples;
                List<PointSample> movingSamples = CurrentDirection == AlignmentDirection.ModelToPointCloud
                    ? modelSamples
                    : cloudSamples;

                AlignmentResult result = AutoAlignmentSolver.Align(anchorSamples, movingSamples, options);
                _session.PendingResult = result;
                DisplayPreviewResult(result);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Auto-Align failed:\n\n" + ex.Message, "AV Snap", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void PickPairInRevit_Click(object sender, RoutedEventArgs e)
        {
            SyncGridToSessionPairs();
            _session.Direction = CurrentDirection;
            _session.IncludeHostModelAsAnchor = IncludeHostModelCheck.IsChecked == true;
            _session.SelectedTabIndex = 1;
            RequestedAction = SnapDialogAction.PickControlPointPair;
            Close();
        }

        private void AddManualPair_Click(object sender, RoutedEventArgs e)
        {
            _pairRows.Add(new ControlPointRowVm
            {
                Label = $"Pair {_pairRows.Count + 1}",
                ResidualDisplay = "—"
            });
            SyncGridToSessionPairs();
        }

        private void RemoveSelectedPair_Click(object sender, RoutedEventArgs e)
        {
            if (ControlPointsGrid.SelectedItem is ControlPointRowVm row)
            {
                _pairRows.Remove(row);
                SyncGridToSessionPairs();
            }
        }

        private void ClearPairs_Click(object sender, RoutedEventArgs e)
        {
            _pairRows.Clear();
            _session.ControlPointPairs.Clear();
        }

        private void SolveControlPoints_Click(object sender, RoutedEventArgs e) => SolveControlPointsInternal(showErrors: true);

        private void SolveControlPointsInternal(bool showErrors)
        {
            SyncGridToSessionPairs();
            if (_session.ControlPointPairs.Count < 2)
            {
                if (showErrors)
                    MessageBox.Show(this, "Pick or enter at least 2 matching control point pairs.", "AV Snap", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                ZAlignmentMode zMode = ControlPointsZModeCombo.SelectedItem is ZAlignmentMode zm ? zm : ZAlignmentMode.AutoFitZ;
                AlignmentOptions options = BuildAlignmentOptions(zMode);
                Vec3 sharedPivot = ComputeCurrentMovingPivot();

                AlignmentResult result = RigidRegistration.SolveFromControlPoints(_session.ControlPointPairs, options, sharedPivot);
                LoadPairsIntoGrid();
                _session.PendingResult = result;
                DisplayPreviewResult(result);
            }
            catch (Exception ex)
            {
                if (showErrors)
                    MessageBox.Show(this, "Control point registration failed:\n\n" + ex.Message, "AV Snap", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void PreviewManualTransform_Click(object sender, RoutedEventArgs e)
        {
            if (!TryParseDouble(ManualYawBox.Text, out double yawDeg) ||
                !TryParseDouble(ManualDxBox.Text, out double dxDisplay) ||
                !TryParseDouble(ManualDyBox.Text, out double dyDisplay) ||
                !TryParseDouble(ManualDzBox.Text, out double dzDisplay))
            {
                MessageBox.Show(this, "Enter valid numeric values for Yaw, ΔX, ΔY, and ΔZ.", "AV Snap", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            Vec3 pivot = ManualPivotCombo.SelectedIndex == 0 ? ComputeCurrentMovingPivot() : Vec3.Zero;
            Vec3 translationFeet = new Vec3(
                UnitConverter.FromDisplayUnitsToFeet(dxDisplay, _displayUnits),
                UnitConverter.FromDisplayUnitsToFeet(dyDisplay, _displayUnits),
                UnitConverter.FromDisplayUnitsToFeet(dzDisplay, _displayUnits));

            RigidYawTransform transform = RigidYawTransform.FromDegrees(yawDeg, pivot, translationFeet);
            var qa = new AlignmentQaReport
            {
                Method = "Manual Rigid Transform",
                Status = AlignmentStatus.NeedsReview,
                Summary = string.Format(
                    CultureInfo.InvariantCulture,
                    "Manual Transform | Yaw: {0:F3}° CCW | Δ: ({1}, {2}, {3})",
                    transform.YawDegrees,
                    UnitConverter.FormatLength(translationFeet.X, _displayUnits),
                    UnitConverter.FormatLength(translationFeet.Y, _displayUnits),
                    UnitConverter.FormatLength(translationFeet.Z, _displayUnits))
            };
            qa.Warnings.Add("Manual transform has not been geometrically verified against point samples.");

            var result = new AlignmentResult
            {
                Transform = transform,
                QaReport = qa,
                Direction = CurrentDirection
            };

            _session.PendingResult = result;
            DisplayPreviewResult(result);
        }

        private void ImportJson_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Import AV Snap Alignment Report",
                Filter = "AV Snap Alignment (*.alignment.json;*.json)|*.alignment.json;*.json|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                Vec3 pivot = ComputeCurrentMovingPivot();
                AlignmentReportDocument reportDoc = AlignmentReportSerializer.LoadFromFile(dlg.FileName, pivot);
                RigidYawTransform tf = InvertImportedJsonCheck.IsChecked == true
                    ? reportDoc.Transform.Inverse().WithPivot(pivot)
                    : reportDoc.Transform;

                ManualYawBox.Text = tf.YawDegrees.ToString("F4", CultureInfo.InvariantCulture);
                ManualDxBox.Text = UnitConverter.FromFeetToDisplayUnits(tf.TranslationFeet.X, _displayUnits).ToString("F4", CultureInfo.InvariantCulture);
                ManualDyBox.Text = UnitConverter.FromFeetToDisplayUnits(tf.TranslationFeet.Y, _displayUnits).ToString("F4", CultureInfo.InvariantCulture);
                ManualDzBox.Text = UnitConverter.FromFeetToDisplayUnits(tf.TranslationFeet.Z, _displayUnits).ToString("F4", CultureInfo.InvariantCulture);

                var result = new AlignmentResult
                {
                    Transform = tf,
                    QaReport = reportDoc.QaReport,
                    Direction = CurrentDirection
                };
                _session.PendingResult = result;
                DisplayPreviewResult(result);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not import alignment JSON:\n\n" + ex.Message, "AV Snap", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ExportJson_Click(object sender, RoutedEventArgs e)
        {
            if (_session.PendingResult == null)
            {
                MessageBox.Show(this, "Compute or preview an alignment first before exporting .alignment.json.", "AV Snap", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new SaveFileDialog
            {
                Title = "Export AV Snap Alignment Report",
                Filter = "AV Snap Alignment (*.alignment.json)|*.alignment.json|JSON (*.json)|*.json",
                FileName = "revit_alignment.alignment.json"
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                string anchorDesc = CurrentDirection == AlignmentDirection.ModelToPointCloud
                    ? string.Join(", ", _session.PointClouds.Where(c => c.IsSelected).Select(c => c.Name))
                    : string.Join(", ", _session.RevitLinks.Where(l => l.IsSelected).Select(l => l.Name));
                string movingDesc = CurrentDirection == AlignmentDirection.ModelToPointCloud
                    ? string.Join(", ", _session.RevitLinks.Where(l => l.IsSelected).Select(l => l.Name))
                    : string.Join(", ", _session.PointClouds.Where(c => c.IsSelected).Select(c => c.Name));

                var reportDoc = new AlignmentReportDocument
                {
                    AnchorDescription = anchorDesc,
                    MovingDescription = movingDesc,
                    Direction = CurrentDirection,
                    Transform = _session.PendingResult.Transform,
                    QaReport = _session.PendingResult.QaReport,
                    Approved = _session.PendingResult.QaReport.Status == AlignmentStatus.Validated,
                    ApprovalNote = "Exported from AV Tools - AV Snap Revit Add-in"
                };

                AlignmentReportSerializer.SaveToFile(dlg.FileName, reportDoc);
                MessageBox.Show(this, "Exported alignment report:\n" + dlg.FileName, "AV Snap", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not export alignment JSON:\n\n" + ex.Message, "AV Snap", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ApplyAlignment_Click(object sender, RoutedEventArgs e)
        {
            if (_session.PendingResult == null) return;
            if (!TryValidateSelections(out var cloudIds, out var linkIds, out _))
                return;

            List<ElementId> movingIds = CurrentDirection == AlignmentDirection.ModelToPointCloud ? linkIds : cloudIds;
            List<ElementId> anchorIds = CurrentDirection == AlignmentDirection.ModelToPointCloud ? cloudIds : linkIds;

            if (_session.PendingResult.QaReport.Status == AlignmentStatus.Failed)
            {
                var confirm = MessageBox.Show(
                    this,
                    "The preview QA status is FAILED (very low overlap or high residuals). Apply this transform anyway?",
                    "AV Snap — Confirm Apply",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes) return;
            }

            try
            {
                AppliedAlignmentRecord record = RevitTransformExecutor.ApplyTransform(
                    _doc,
                    movingIds,
                    anchorIds,
                    _session.PendingResult.Transform,
                    CurrentDirection,
                    ProtectAnchorCheck.IsChecked == true,
                    PinMovingAfterCheck.IsChecked == true);

                UpdateUndoButtonState();
                RefreshElementPinStates();

                string directionLabel = CurrentDirection == AlignmentDirection.ModelToPointCloud
                    ? "Model → Point Cloud"
                    : "Point Cloud → Model";

                MessageBox.Show(
                    this,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Alignment applied ({0}).\n\n" +
                        "• Elements moved together: {1}\n" +
                        "• Relative alignment drift: {2:F6} ft\n" +
                        "• Yaw: {3:F3}° CCW\n" +
                        "• Translation (at pivot): ΔX={4}, ΔY={5}, ΔZ={6}\n\n" +
                        "You can revert cleanly with 'Undo Last Snap' or Revit's Ctrl+Z.",
                        directionLabel,
                        record.MovedElementIds.Count,
                        record.MaxRelativeDriftFeet,
                        record.AppliedTransform.YawDegrees,
                        UnitConverter.FormatDualLength(record.AppliedTransform.TranslationFeet.X),
                        UnitConverter.FormatDualLength(record.AppliedTransform.TranslationFeet.Y),
                        UnitConverter.FormatDualLength(record.AppliedTransform.TranslationFeet.Z)),
                    "AV Snap — Alignment Complete",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not apply alignment:\n\n" + ex.Message, "AV Snap — Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UndoLast_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (RevitTransformExecutor.RevertLastAlignment(_doc))
                {
                    UpdateUndoButtonState();
                    RefreshElementPinStates();
                    MessageBox.Show(this, "Reverted the last AV Snap alignment and restored previous pin states.", "AV Snap", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not revert alignment:\n\n" + ex.Message, "AV Snap — Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            RequestedAction = SnapDialogAction.None;
            Close();
        }

        private void DisplayPreviewResult(AlignmentResult result)
        {
            RigidYawTransform tf = result.Transform;
            AlignmentQaReport qa = result.QaReport;

            QaSummaryText.Text = qa.Summary;
            string details = string.Format(
                CultureInfo.InvariantCulture,
                "Yaw: {0:F3}° CCW | Pivot ΔX: {1}, ΔY: {2}, ΔZ: {3}",
                tf.YawDegrees,
                UnitConverter.FormatDualLength(tf.TranslationFeet.X),
                UnitConverter.FormatDualLength(tf.TranslationFeet.Y),
                UnitConverter.FormatDualLength(tf.TranslationFeet.Z));

            if (qa.Warnings.Count > 0)
            {
                details += "\nNote: " + string.Join(" ", qa.Warnings);
            }

            TransformDetailsText.Text = details;

            switch (qa.Status)
            {
                case AlignmentStatus.Validated:
                    SetStatusBadge("VALIDATED", "#1F3B2A", "#88D498");
                    break;
                case AlignmentStatus.NeedsReview:
                    SetStatusBadge("NEEDS REVIEW", "#3E3219", "#E5C983");
                    break;
                default:
                    SetStatusBadge("FAILED", "#451E22", "#F28B82");
                    break;
            }

            ApplyButton.IsEnabled = true;
        }

        private void SetStatusBadge(string text, string bgHex, string fgHex)
        {
            StatusBadgeText.Text = text;
            StatusBadgeBorder.Background = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(bgHex));
            StatusBadgeText.Foreground = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(fgHex));
        }

        private void UpdateUndoButtonState()
        {
            UndoLastButton.IsEnabled = RevitTransformExecutor.LastApplied != null &&
                string.Equals(RevitTransformExecutor.LastApplied.DocumentTitle, _doc.Title, StringComparison.Ordinal);
        }

        private void RefreshElementPinStates()
        {
            foreach (var c in _session.PointClouds)
            {
                if (_doc.GetElement(c.ElementId) is Element el) c.IsPinned = el.Pinned;
            }
            foreach (var l in _session.RevitLinks)
            {
                if (_doc.GetElement(l.ElementId) is Element el) l.IsPinned = el.Pinned;
            }
            PointCloudsListBox.Items.Refresh();
            RevitLinksListBox.Items.Refresh();
        }

        private Vec3 ComputeCurrentMovingPivot()
        {
            var movingIds = CurrentDirection == AlignmentDirection.ModelToPointCloud
                ? _session.RevitLinks.Where(l => l.IsSelected && l.IsLoaded).Select(l => l.ElementId).ToList()
                : _session.PointClouds.Where(c => c.IsSelected).Select(c => c.ElementId).ToList();

            return movingIds.Count > 0 ? RevitGeometryExtractor.ComputeSharedCentroid(_doc, movingIds) : Vec3.Zero;
        }

        private void LoadPairsIntoGrid()
        {
            _pairRows.Clear();
            for (int i = 0; i < _session.ControlPointPairs.Count; i++)
            {
                var p = _session.ControlPointPairs[i];
                _pairRows.Add(new ControlPointRowVm
                {
                    Label = string.IsNullOrWhiteSpace(p.Label) ? $"Pair {i + 1}" : p.Label,
                    MovingX = UnitConverter.FromFeetToDisplayUnits(p.MovingPointFeet.X, _displayUnits),
                    MovingY = UnitConverter.FromFeetToDisplayUnits(p.MovingPointFeet.Y, _displayUnits),
                    MovingZ = UnitConverter.FromFeetToDisplayUnits(p.MovingPointFeet.Z, _displayUnits),
                    AnchorX = UnitConverter.FromFeetToDisplayUnits(p.AnchorPointFeet.X, _displayUnits),
                    AnchorY = UnitConverter.FromFeetToDisplayUnits(p.AnchorPointFeet.Y, _displayUnits),
                    AnchorZ = UnitConverter.FromFeetToDisplayUnits(p.AnchorPointFeet.Z, _displayUnits),
                    ResidualDisplay = p.ResidualFeet > 0 ? UnitConverter.FormatLength(p.ResidualFeet, _displayUnits, 3) : "—"
                });
            }
        }

        private void SyncGridToSessionPairs()
        {
            _session.ControlPointPairs.Clear();
            foreach (var r in _pairRows)
            {
                _session.ControlPointPairs.Add(new ControlPointPair
                {
                    Label = r.Label,
                    MovingPointFeet = new Vec3(
                        UnitConverter.FromDisplayUnitsToFeet(r.MovingX, _displayUnits),
                        UnitConverter.FromDisplayUnitsToFeet(r.MovingY, _displayUnits),
                        UnitConverter.FromDisplayUnitsToFeet(r.MovingZ, _displayUnits)),
                    AnchorPointFeet = new Vec3(
                        UnitConverter.FromDisplayUnitsToFeet(r.AnchorX, _displayUnits),
                        UnitConverter.FromDisplayUnitsToFeet(r.AnchorY, _displayUnits),
                        UnitConverter.FromDisplayUnitsToFeet(r.AnchorZ, _displayUnits))
                });
            }
        }

        private static bool TryParseDouble(string? text, out double value) =>
            double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            || double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }
}
