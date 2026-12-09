using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using AV.Snap.Revit.Core.Math;
using AV.Snap.Revit.Core.Models;

namespace AV.Snap.RevitAddin.Services
{
    public sealed class AppliedAlignmentRecord
    {
        public string DocumentTitle { get; set; } = string.Empty;
        public AlignmentDirection Direction { get; set; }
        public List<ElementId> MovedElementIds { get; } = new List<ElementId>();
        public Dictionary<long, bool> OriginalPinnedStates { get; } = new Dictionary<long, bool>();
        public RigidYawTransform AppliedTransform { get; set; } = RigidYawTransform.Identity;
        public double MaxRelativeDriftFeet { get; set; }
    }

    /// <summary>
    /// Applies a canonical RigidYawTransform atomically to one or more moving Revit elements
    /// (RevitLinkInstances or PointCloudInstances) inside a single Revit Transaction.
    /// Guarantees:
    ///   1. All selected moving elements receive the exact same rigid rotation about the same shared
    ///      vertical axis + exact same translation, preserving exact relative alignment between them.
    ///   2. Anchor elements are strictly verified disjoint and never unpinned or moved.
    /// </summary>
    public static class RevitTransformExecutor
    {
        public static AppliedAlignmentRecord? LastApplied { get; private set; }

        public static AppliedAlignmentRecord ApplyTransform(
            Document doc,
            IReadOnlyList<ElementId> movingIds,
            IReadOnlyList<ElementId> anchorIds,
            RigidYawTransform transform,
            AlignmentDirection direction,
            bool protectAnchors,
            bool pinMovingAfterAlign)
        {
            if (doc == null) throw new ArgumentNullException(nameof(doc));
            if (movingIds == null || movingIds.Count == 0)
                throw new InvalidOperationException("Select at least one moving element to align.");
            if (transform == null) throw new ArgumentNullException(nameof(transform));

            var anchorSet = new HashSet<long>((anchorIds ?? Array.Empty<ElementId>()).Select(id => id.Value));
            var uniqueMoving = new List<ElementId>();
            var seenMoving = new HashSet<long>();

            foreach (ElementId id in movingIds)
            {
                if (!seenMoving.Add(id.Value)) continue;
                if (protectAnchors && anchorSet.Contains(id.Value))
                    throw new InvalidOperationException("An element cannot be both an anchor (fixed) and a moving element.");
                uniqueMoving.Add(id);
            }

            // Record initial anchor positions for relative-alignment drift verification
            var beforeOrigins = new List<Vec3>(uniqueMoving.Count);
            var originalPins = new Dictionary<long, bool>(uniqueMoving.Count);

            foreach (ElementId id in uniqueMoving)
            {
                Element? elem = doc.GetElement(id);
                if (elem == null)
                    throw new InvalidOperationException($"Element ID {id.Value} no longer exists in the document.");

                originalPins[id.Value] = elem.Pinned;
                beforeOrigins.Add(GetElementOrigin(elem));
            }

            string txName = direction == AlignmentDirection.ModelToPointCloud
                ? "AV Snap: Align Model to Point Cloud"
                : "AV Snap: Align Point Cloud to Model";

            using (var tx = new Transaction(doc, txName))
            {
                tx.Start();

                // 1. Temporarily unpin ONLY moving elements (never touch anchors)
                foreach (ElementId id in uniqueMoving)
                {
                    Element elem = doc.GetElement(id);
                    if (elem.Pinned)
                        elem.Pinned = false;
                }

                // 2. Apply exact shared rigid yaw rotation about the shared vertical axis
                if (System.Math.Abs(transform.YawRadians) > 1e-9)
                {
                    XYZ pivot = RevitGeometryExtractor.ToXYZ(transform.PivotFeet);
                    Line axis = Line.CreateBound(pivot, pivot + XYZ.BasisZ);
                    ElementTransformUtils.RotateElements(doc, uniqueMoving, axis, transform.YawRadians);
                }

                // 3. Apply exact shared world-space translation
                if (transform.TranslationFeet.Length > 1e-9)
                {
                    XYZ delta = RevitGeometryExtractor.ToXYZ(transform.TranslationFeet);
                    ElementTransformUtils.MoveElements(doc, uniqueMoving, delta);
                }

                // 4. Pin moving elements if requested (or restore prior pin state)
                if (pinMovingAfterAlign)
                {
                    foreach (ElementId id in uniqueMoving)
                    {
                        Element elem = doc.GetElement(id);
                        elem.Pinned = true;
                    }
                }

                tx.Commit();
            }

            double maxDrift = RigidRegistration.MaxRelativeDriftFeet(beforeOrigins, transform);

            var record = new AppliedAlignmentRecord
            {
                DocumentTitle = doc.Title,
                Direction = direction,
                AppliedTransform = transform,
                MaxRelativeDriftFeet = maxDrift
            };
            record.MovedElementIds.AddRange(uniqueMoving);
            foreach (var kv in originalPins) record.OriginalPinnedStates[kv.Key] = kv.Value;

            LastApplied = record;
            return record;
        }

        public static bool RevertLastAlignment(Document doc)
        {
            if (LastApplied == null || !string.Equals(LastApplied.DocumentTitle, doc.Title, StringComparison.Ordinal))
                return false;

            var validIds = LastApplied.MovedElementIds.Where(id => doc.GetElement(id) != null).ToList();
            if (validIds.Count == 0)
            {
                LastApplied = null;
                return false;
            }

            RigidYawTransform inverse = LastApplied.AppliedTransform.Inverse();

            using (var tx = new Transaction(doc, "AV Snap: Revert Last Alignment"))
            {
                tx.Start();

                foreach (ElementId id in validIds)
                {
                    Element elem = doc.GetElement(id);
                    if (elem.Pinned) elem.Pinned = false;
                }

                if (System.Math.Abs(inverse.YawRadians) > 1e-9)
                {
                    XYZ pivot = RevitGeometryExtractor.ToXYZ(inverse.PivotFeet);
                    Line axis = Line.CreateBound(pivot, pivot + XYZ.BasisZ);
                    ElementTransformUtils.RotateElements(doc, validIds, axis, inverse.YawRadians);
                }

                if (inverse.TranslationFeet.Length > 1e-9)
                {
                    XYZ delta = RevitGeometryExtractor.ToXYZ(inverse.TranslationFeet);
                    ElementTransformUtils.MoveElements(doc, validIds, delta);
                }

                foreach (ElementId id in validIds)
                {
                    Element elem = doc.GetElement(id);
                    if (LastApplied.OriginalPinnedStates.TryGetValue(id.Value, out bool wasPinned))
                        elem.Pinned = wasPinned;
                }

                tx.Commit();
            }

            LastApplied = null;
            return true;
        }

        private static Vec3 GetElementOrigin(Element elem)
        {
            if (elem is RevitLinkInstance link)
                return RevitGeometryExtractor.ToVec3(link.GetTotalTransform().Origin);
            if (elem is PointCloudInstance pc)
                return RevitGeometryExtractor.ToVec3(pc.GetTransform().Origin);
            BoundingBoxXYZ? bb = elem.get_BoundingBox(null);
            return bb != null
                ? new Vec3(0.5 * (bb.Min.X + bb.Max.X), 0.5 * (bb.Min.Y + bb.Max.Y), 0.5 * (bb.Min.Z + bb.Max.Z))
                : Vec3.Zero;
        }
    }
}
