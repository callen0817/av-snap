using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using AV.Snap.Revit.Core.Models;
using AV.Snap.Revit.Core.Settings;
using AV.Snap.RevitAddin.Services;
using AV.Snap.RevitAddin.UI;

namespace AV.Snap.RevitAddin.Commands
{
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public sealed class CommandModelToCloud : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            SnapCommandRunner.RunAlignmentStudio(commandData, AlignmentDirection.ModelToPointCloud, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public sealed class CommandCloudToModel : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            SnapCommandRunner.RunAlignmentStudio(commandData, AlignmentDirection.PointCloudToModel, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public sealed class CommandSnapSettings : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                SnapSettings current = SnapSettings.Load();
                var window = new SnapSettingsWindow(current);
                window.ShowDialog();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = "Failed to open AV Snap Settings: " + ex.Message;
                return Result.Failed;
            }
        }
    }

    internal static class SnapCommandRunner
    {
        public static Result RunAlignmentStudio(
            ExternalCommandData commandData,
            AlignmentDirection initialDirection,
            ref string message)
        {
            try
            {
                UIDocument? uidoc = commandData.Application.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null)
                {
                    TaskDialog.Show("AV Snap", "Please open a Revit project document before running AV Snap.");
                    return Result.Cancelled;
                }

                Document doc = uidoc.Document;
                if (doc.IsFamilyDocument)
                {
                    TaskDialog.Show("AV Snap", "AV Snap operates in Revit Project documents (.rvt). Please switch to a project view.");
                    return Result.Cancelled;
                }

                SnapSettings settings = SnapSettings.Load();
                var preselectedIds = new HashSet<long>(uidoc.Selection.GetElementIds().Select(id => id.Value));

                var sessionState = new SnapSessionState
                {
                    Direction = initialDirection,
                    SelectedTabIndex = 0,
                    PointClouds = RevitGeometryExtractor.GetPointClouds(doc, preselectedIds),
                    RevitLinks = RevitGeometryExtractor.GetRevitLinks(doc, preselectedIds),
                    IncludeHostModelAsAnchor = false
                };

                // If aligning Cloud -> Model and there are no loaded links, default to Host Model as anchor
                if (initialDirection == AlignmentDirection.PointCloudToModel &&
                    !sessionState.RevitLinks.Any(l => l.IsLoaded))
                {
                    sessionState.IncludeHostModelAsAnchor = true;
                }

                while (true)
                {
                    var dialog = new SnapAlignmentWindow(uidoc, settings, sessionState);
                    dialog.ShowDialog();

                    if (dialog.RequestedAction == SnapDialogAction.PickControlPointPair)
                    {
                        if (TryPickControlPointPair(uidoc, sessionState.Direction, out ControlPointPair? pickedPair) &&
                            pickedPair != null)
                        {
                            pickedPair.Label = $"Pair {sessionState.ControlPointPairs.Count + 1}";
                            sessionState.ControlPointPairs.Add(pickedPair);
                        }
                        sessionState.SelectedTabIndex = 1; // Return directly to Control Points tab
                        continue;
                    }

                    break;
                }

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = "AV Snap error: " + ex.Message;
                TaskDialog.Show("AV Snap — Error", ex.Message);
                return Result.Failed;
            }
        }

        private static bool TryPickControlPointPair(
            UIDocument uidoc,
            AlignmentDirection direction,
            out ControlPointPair? pair)
        {
            pair = null;
            Document doc = uidoc.Document;
            View activeView = doc.ActiveView;

            // Ensure a valid SketchPlane exists if the user is picking in a 3D view without one
            bool createdTempSketchPlane = false;
            try
            {
                if (activeView is View3D && activeView.SketchPlane == null)
                {
                    using (var tx = new Transaction(doc, "AV Snap: Set Pick Work Plane"))
                    {
                        tx.Start();
                        Plane plane = Plane.CreateByNormalAndOrigin(XYZ.BasisZ, XYZ.Zero);
                        activeView.SketchPlane = SketchPlane.Create(doc, plane);
                        tx.Commit();
                        createdTempSketchPlane = true;
                    }
                }
            }
            catch
            {
                // Non-fatal; Revit will use existing active plane if available
            }

            try
            {
                string movingLabel = direction == AlignmentDirection.ModelToPointCloud
                    ? "MOVING Revit Link / Model"
                    : "MOVING Point Cloud";
                string anchorLabel = direction == AlignmentDirection.ModelToPointCloud
                    ? "FIXED Anchor Point Cloud"
                    : "FIXED Anchor Model / Link";

                ObjectSnapTypes snaps = ObjectSnapTypes.Endpoints
                    | ObjectSnapTypes.Midpoints
                    | ObjectSnapTypes.Intersections
                    | ObjectSnapTypes.Nearest
                    | ObjectSnapTypes.Points;

                XYZ movingPt = uidoc.Selection.PickPoint(snaps, $"AV Snap [1/2]: Pick point on {movingLabel} (ESC to cancel)");
                XYZ anchorPt = uidoc.Selection.PickPoint(snaps, $"AV Snap [2/2]: Pick matching point on {anchorLabel} (ESC to cancel)");

                pair = new ControlPointPair
                {
                    MovingPointFeet = RevitGeometryExtractor.ToVec3(movingPt),
                    AnchorPointFeet = RevitGeometryExtractor.ToVec3(anchorPt)
                };
                return true;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                TaskDialog.Show(
                    "AV Snap — Point Pick",
                    "Could not pick points in the active view. Switch to a Floor Plan, Section, or 3D view with an active work plane and try again.\n\nDetails: " + ex.Message);
                return false;
            }
            finally
            {
                _ = createdTempSketchPlane;
            }
        }
    }
}
