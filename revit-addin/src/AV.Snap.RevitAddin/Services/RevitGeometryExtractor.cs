using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.PointClouds;
using AV.Snap.Revit.Core.Models;

namespace AV.Snap.RevitAddin.Services
{
    public sealed class DocumentElementItem
    {
        public long ElementIdValue { get; set; }
        public ElementId ElementId { get; set; } = ElementId.InvalidElementId;
        public string Name { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public bool IsPinned { get; set; }
        public bool IsLoaded { get; set; } = true;
        public bool IsSelected { get; set; }
        public Vec3 BoundingCentroidFeet { get; set; }

        public string DisplayLabel => string.Format(
            CultureInfo.InvariantCulture,
            "{0}{1}{2}  [ID {3}]",
            Name,
            IsPinned ? "  (Pinned)" : string.Empty,
            IsLoaded ? string.Empty : "  (Unloaded)",
            ElementIdValue);
    }

    /// <summary>
    /// Dynamically discovers all PointCloudInstances and RevitLinkInstances in any Revit document
    /// and extracts world-space 3D geometry samples for generic two-way alignment.
    /// </summary>
    public static class RevitGeometryExtractor
    {
        private static readonly BuiltInCategory[] ModelSampleCategories =
        {
            BuiltInCategory.OST_Walls,
            BuiltInCategory.OST_StructuralColumns,
            BuiltInCategory.OST_Columns,
            BuiltInCategory.OST_Floors,
            BuiltInCategory.OST_StructuralFraming,
            BuiltInCategory.OST_Roofs,
            BuiltInCategory.OST_Ceilings,
            BuiltInCategory.OST_Stairs,
            BuiltInCategory.OST_Doors,
            BuiltInCategory.OST_Windows,
            BuiltInCategory.OST_GenericModel
        };

        public static DisplayUnitSystem ResolveDisplayUnits(Document doc, DisplayUnitSystem preference)
        {
            if (preference != DisplayUnitSystem.AutoFromRevit)
                return preference;

            try
            {
                FormatOptions opts = doc.GetUnits().GetFormatOptions(SpecTypeId.Length);
                ForgeTypeId unitId = opts.GetUnitTypeId();
                if (unitId == UnitTypeId.Meters)
                    return DisplayUnitSystem.Metres;
                if (unitId == UnitTypeId.Millimeters)
                    return DisplayUnitSystem.Millimetres;
            }
            catch
            {
                // Fallback to feet
            }

            return DisplayUnitSystem.Feet;
        }

        public static List<DocumentElementItem> GetPointClouds(Document doc, ISet<long>? preselectedIds = null)
        {
            var list = new List<DocumentElementItem>();
            var collector = new FilteredElementCollector(doc)
                .OfClass(typeof(PointCloudInstance));

            foreach (PointCloudInstance pc in collector.Cast<PointCloudInstance>())
            {
                long idVal = pc.Id.Value;
                string name = pc.Name;
                try
                {
                    if (doc.GetElement(pc.GetTypeId()) is PointCloudType pct && !string.IsNullOrWhiteSpace(pct.Name))
                    {
                        name = string.IsNullOrWhiteSpace(name) || string.Equals(name, pct.Name, StringComparison.OrdinalIgnoreCase)
                            ? pct.Name
                            : $"{pct.Name} : {name}";
                    }
                }
                catch
                {
                    // Keep instance name
                }

                BoundingBoxXYZ? bb = pc.get_BoundingBox(null);
                Vec3 center = bb != null
                    ? new Vec3(0.5 * (bb.Min.X + bb.Max.X), 0.5 * (bb.Min.Y + bb.Max.Y), 0.5 * (bb.Min.Z + bb.Max.Z))
                    : ToVec3(pc.GetTransform().Origin);

                list.Add(new DocumentElementItem
                {
                    ElementId = pc.Id,
                    ElementIdValue = idVal,
                    Name = string.IsNullOrWhiteSpace(name) ? $"Point Cloud {idVal}" : name,
                    Kind = "Point Cloud",
                    IsPinned = pc.Pinned,
                    IsLoaded = true,
                    IsSelected = preselectedIds != null && preselectedIds.Contains(idVal),
                    BoundingCentroidFeet = center
                });
            }

            // If user had no clouds preselected and there is at least one cloud, pre-check all clouds by default
            if (list.Count > 0 && !list.Any(i => i.IsSelected))
            {
                foreach (var item in list) item.IsSelected = true;
            }

            return list.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static List<DocumentElementItem> GetRevitLinks(Document doc, ISet<long>? preselectedIds = null)
        {
            var list = new List<DocumentElementItem>();
            var collector = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance));

            foreach (RevitLinkInstance link in collector.Cast<RevitLinkInstance>())
            {
                long idVal = link.Id.Value;
                Document? linkDoc = link.GetLinkDocument();
                bool isLoaded = linkDoc != null;
                string name = link.Name;
                if (linkDoc != null && !string.IsNullOrWhiteSpace(linkDoc.Title))
                    name = linkDoc.Title;

                BoundingBoxXYZ? bb = link.get_BoundingBox(null);
                Vec3 center = bb != null
                    ? new Vec3(0.5 * (bb.Min.X + bb.Max.X), 0.5 * (bb.Min.Y + bb.Max.Y), 0.5 * (bb.Min.Z + bb.Max.Z))
                    : ToVec3(link.GetTotalTransform().Origin);

                list.Add(new DocumentElementItem
                {
                    ElementId = link.Id,
                    ElementIdValue = idVal,
                    Name = string.IsNullOrWhiteSpace(name) ? $"Revit Link {idVal}" : name,
                    Kind = "Revit Link",
                    IsPinned = link.Pinned,
                    IsLoaded = isLoaded,
                    IsSelected = isLoaded && preselectedIds != null && preselectedIds.Contains(idVal),
                    BoundingCentroidFeet = center
                });
            }

            // If user had no links preselected, pre-check all loaded links by default
            if (list.Any(i => i.IsLoaded) && !list.Any(i => i.IsSelected))
            {
                foreach (var item in list.Where(i => i.IsLoaded)) item.IsSelected = true;
            }

            return list.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static BoundingBoxXYZ? GetActiveSectionBoxWorldBounds(View? activeView)
        {
            if (activeView is View3D view3D && view3D.IsSectionBoxActive)
            {
                BoundingBoxXYZ box = view3D.GetSectionBox();
                if (box != null)
                {
                    Transform t = box.Transform ?? Transform.Identity;
                    XYZ[] corners =
                    {
                        t.OfPoint(new XYZ(box.Min.X, box.Min.Y, box.Min.Z)),
                        t.OfPoint(new XYZ(box.Max.X, box.Min.Y, box.Min.Z)),
                        t.OfPoint(new XYZ(box.Min.X, box.Max.Y, box.Min.Z)),
                        t.OfPoint(new XYZ(box.Max.X, box.Max.Y, box.Min.Z)),
                        t.OfPoint(new XYZ(box.Min.X, box.Min.Y, box.Max.Z)),
                        t.OfPoint(new XYZ(box.Max.X, box.Min.Y, box.Max.Z)),
                        t.OfPoint(new XYZ(box.Min.X, box.Max.Y, box.Max.Z)),
                        t.OfPoint(new XYZ(box.Max.X, box.Max.Y, box.Max.Z))
                    };
                    double minX = corners.Min(c => c.X), maxX = corners.Max(c => c.X);
                    double minY = corners.Min(c => c.Y), maxY = corners.Max(c => c.Y);
                    double minZ = corners.Min(c => c.Z), maxZ = corners.Max(c => c.Z);
                    return new BoundingBoxXYZ { Min = new XYZ(minX, minY, minZ), Max = new XYZ(maxX, maxY, maxZ) };
                }
            }
            return null;
        }

        /// <summary>
        /// Samples world-space 3D points from selected PointCloudInstances using Revit's native PointCloudFilter API.
        /// Properly transforms CloudPoint local coordinates through PointCloudInstance.GetTransform().
        /// </summary>
        public static List<PointSample> SamplePointClouds(
            Document doc,
            IReadOnlyList<ElementId> pointCloudIds,
            int maxTotalPoints,
            BoundingBoxXYZ? optionalWorldCrop = null)
        {
            var result = new List<PointSample>(System.Math.Min(maxTotalPoints, 65536));
            if (pointCloudIds == null || pointCloudIds.Count == 0)
                return result;

            int perCloudBudget = System.Math.Max(1000, System.Math.Min(999999, maxTotalPoints / pointCloudIds.Count));

            foreach (ElementId id in pointCloudIds)
            {
                if (!(doc.GetElement(id) is PointCloudInstance pc))
                    continue;

                BoundingBoxXYZ? bb = pc.get_BoundingBox(null);
                if (bb == null) continue;

                XYZ min = bb.Min;
                XYZ max = bb.Max;
                if (optionalWorldCrop != null)
                {
                    min = new XYZ(
                        System.Math.Max(min.X, optionalWorldCrop.Min.X),
                        System.Math.Max(min.Y, optionalWorldCrop.Min.Y),
                        System.Math.Max(min.Z, optionalWorldCrop.Min.Z));
                    max = new XYZ(
                        System.Math.Min(max.X, optionalWorldCrop.Max.X),
                        System.Math.Min(max.Y, optionalWorldCrop.Max.Y),
                        System.Math.Min(max.Z, optionalWorldCrop.Max.Z));
                    if (min.X >= max.X || min.Y >= max.Y || min.Z >= max.Z)
                        continue;
                }

                // Pad slightly so boundary points aren't clipped
                const double pad = 1.0;
                var planes = new List<Plane>
                {
                    Plane.CreateByNormalAndOrigin(XYZ.BasisX, new XYZ(min.X - pad, 0, 0)),
                    Plane.CreateByNormalAndOrigin(-XYZ.BasisX, new XYZ(max.X + pad, 0, 0)),
                    Plane.CreateByNormalAndOrigin(XYZ.BasisY, new XYZ(0, min.Y - pad, 0)),
                    Plane.CreateByNormalAndOrigin(-XYZ.BasisY, new XYZ(0, max.Y + pad, 0)),
                    Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, min.Z - pad)),
                    Plane.CreateByNormalAndOrigin(-XYZ.BasisZ, new XYZ(0, 0, max.Z + pad))
                };

                PointCloudFilter filter = PointCloudFilterFactory.CreateMultiPlaneFilter(planes);
                double diag = min.DistanceTo(max);
                double avgDist = System.Math.Max(0.15, System.Math.Min(2.0, diag / 250.0));

                Transform pcTransform = pc.GetTransform();
                PointCollection? pts = pc.GetPoints(filter, avgDist, perCloudBudget);
                if (pts == null) continue;

                foreach (CloudPoint cp in pts)
                {
                    XYZ world = pcTransform.OfPoint(new XYZ(cp.X, cp.Y, cp.Z));
                    result.Add(new PointSample(ToVec3(world)));
                }
            }

            return result;
        }

        /// <summary>
        /// Samples world-space 3D surface points and normals from selected RevitLinkInstances and/or the Host Model.
        /// </summary>
        public static List<PointSample> SampleModelGeometry(
            Document hostDoc,
            IReadOnlyList<ElementId> linkIds,
            bool includeHostModel,
            int maxTotalPoints,
            BoundingBoxXYZ? optionalWorldCrop = null)
        {
            var rawSamples = new List<PointSample>(System.Math.Min(maxTotalPoints * 2, 120000));
            var geomOptions = new Options
            {
                DetailLevel = ViewDetailLevel.Coarse,
                ComputeReferences = false,
                IncludeNonVisibleObjects = false
            };

            int sourceCount = (linkIds?.Count ?? 0) + (includeHostModel ? 1 : 0);
            if (sourceCount == 0) return rawSamples;
            int budgetPerSource = System.Math.Max(2000, maxTotalPoints / sourceCount);

            if (linkIds != null)
            {
                foreach (ElementId id in linkIds)
                {
                    if (!(hostDoc.GetElement(id) is RevitLinkInstance link))
                        continue;
                    Document? linkDoc = link.GetLinkDocument();
                    if (linkDoc == null) continue;
                    Transform totalTransform = link.GetTotalTransform();
                    CollectDocumentSamples(linkDoc, totalTransform, geomOptions, budgetPerSource, optionalWorldCrop, rawSamples);
                }
            }

            if (includeHostModel)
            {
                CollectDocumentSamples(hostDoc, Transform.Identity, geomOptions, budgetPerSource, optionalWorldCrop, rawSamples);
            }

            if (rawSamples.Count <= maxTotalPoints)
                return rawSamples;

            // Deterministic uniform subsample to stay within budget
            var reduced = new List<PointSample>(maxTotalPoints);
            double stride = (double)rawSamples.Count / maxTotalPoints;
            for (int i = 0; i < maxTotalPoints; i++)
            {
                int idx = (int)System.Math.Floor(i * stride);
                if (idx >= rawSamples.Count) idx = rawSamples.Count - 1;
                reduced.Add(rawSamples[idx]);
            }
            return reduced;
        }

        private static void CollectDocumentSamples(
            Document doc,
            Transform toHostTransform,
            Options geomOptions,
            int budget,
            BoundingBoxXYZ? worldCrop,
            List<PointSample> output)
        {
            var catFilter = new ElementMulticategoryFilter(ModelSampleCategories);
            var elements = new FilteredElementCollector(doc)
                .WherePasses(catFilter)
                .WhereElementIsNotElementType()
                .ToElements();

            int initialCount = output.Count;
            int hardCap = initialCount + (budget * 2);

            foreach (Element elem in elements)
            {
                if (output.Count >= hardCap) break;
                if (elem is RevitLinkInstance || elem is PointCloudInstance) continue;

                GeometryElement? geom;
                try
                {
                    geom = elem.get_Geometry(geomOptions);
                }
                catch
                {
                    continue;
                }

                if (geom == null) continue;
                TraverseGeometry(geom, toHostTransform, worldCrop, output, hardCap);
            }
        }

        private static void TraverseGeometry(
            GeometryElement geomElem,
            Transform currentTransform,
            BoundingBoxXYZ? worldCrop,
            List<PointSample> output,
            int hardCap)
        {
            foreach (GeometryObject obj in geomElem)
            {
                if (output.Count >= hardCap) return;

                if (obj is Solid solid)
                {
                    if (solid.Faces.Size == 0 || solid.Volume <= 1e-6) continue;
                    SampleSolidFaces(solid, currentTransform, worldCrop, output, hardCap);
                }
                else if (obj is Mesh mesh)
                {
                    SampleMesh(mesh, currentTransform, worldCrop, output, hardCap);
                }
                else if (obj is GeometryInstance inst)
                {
                    Transform combined = currentTransform.Multiply(inst.Transform);
                    GeometryElement? symGeom = inst.GetSymbolGeometry();
                    if (symGeom != null)
                        TraverseGeometry(symGeom, combined, worldCrop, output, hardCap);
                }
            }
        }

        private static void SampleSolidFaces(
            Solid solid,
            Transform transform,
            BoundingBoxXYZ? worldCrop,
            List<PointSample> output,
            int hardCap)
        {
            foreach (Face face in solid.Faces)
            {
                if (output.Count >= hardCap) return;
                Mesh? mesh;
                try
                {
                    mesh = face.Triangulate(0.25);
                }
                catch
                {
                    continue;
                }

                if (mesh != null)
                    SampleMesh(mesh, transform, worldCrop, output, hardCap);
            }
        }

        private static void SampleMesh(
            Mesh mesh,
            Transform transform,
            BoundingBoxXYZ? worldCrop,
            List<PointSample> output,
            int hardCap)
        {
            int triCount = mesh.NumTriangles;
            for (int t = 0; t < triCount; t++)
            {
                if (output.Count >= hardCap) return;
                MeshTriangle tri = mesh.get_Triangle(t);
                Vec3 v0 = ToVec3(transform.OfPoint(tri.get_Vertex(0)));
                Vec3 v1 = ToVec3(transform.OfPoint(tri.get_Vertex(1)));
                Vec3 v2 = ToVec3(transform.OfPoint(tri.get_Vertex(2)));

                Vec3 cross = Vec3.Cross(v1 - v0, v2 - v0);
                double area = 0.5 * cross.Length;
                if (area < 0.05) continue; // Ignore tiny detail triangles (< ~0.05 sq ft)

                Vec3 normal = cross.Normalized();

                // Always emit triangle centroid
                Vec3 centroid = (v0 + v1 + v2) / 3.0;
                AddSampleIfInCrop(centroid, normal, worldCrop, output);

                // Area-weighted deterministic subdivision on larger walls/slabs (1 point per ~4 sq ft, capped)
                int extra = System.Math.Min(12, (int)(area / 4.0));
                if (extra > 0)
                {
                    int gridN = System.Math.Max(2, (int)System.Math.Ceiling(System.Math.Sqrt(extra + 1)));
                    for (int i = 0; i < gridN && output.Count < hardCap; i++)
                    {
                        for (int j = 0; j < gridN - i && output.Count < hardCap; j++)
                        {
                            double u = (i + 0.33) / gridN;
                            double v = (j + 0.33) / gridN;
                            double w = 1.0 - u - v;
                            if (w < 0.0) continue;
                            Vec3 p = (v0 * w) + (v1 * u) + (v2 * v);
                            AddSampleIfInCrop(p, normal, worldCrop, output);
                        }
                    }
                }
            }
        }

        private static void AddSampleIfInCrop(Vec3 point, Vec3 normal, BoundingBoxXYZ? crop, List<PointSample> output)
        {
            if (crop != null)
            {
                if (point.X < crop.Min.X || point.X > crop.Max.X ||
                    point.Y < crop.Min.Y || point.Y > crop.Max.Y ||
                    point.Z < crop.Min.Z || point.Z > crop.Max.Z)
                {
                    return;
                }
            }
            output.Add(new PointSample(point, normal, hasNormal: true));
        }

        public static Vec3 ComputeSharedCentroid(Document doc, IReadOnlyList<ElementId> elementIds)
        {
            double sx = 0, sy = 0, sz = 0;
            int count = 0;
            foreach (ElementId id in elementIds)
            {
                Element? elem = doc.GetElement(id);
                if (elem == null) continue;
                BoundingBoxXYZ? bb = elem.get_BoundingBox(null);
                if (bb != null)
                {
                    sx += 0.5 * (bb.Min.X + bb.Max.X);
                    sy += 0.5 * (bb.Min.Y + bb.Max.Y);
                    sz += 0.5 * (bb.Min.Z + bb.Max.Z);
                    count++;
                }
            }
            return count > 0 ? new Vec3(sx / count, sy / count, sz / count) : Vec3.Zero;
        }

        public static Vec3 ToVec3(XYZ xyz) => new Vec3(xyz.X, xyz.Y, xyz.Z);
        public static XYZ ToXYZ(Vec3 v) => new XYZ(v.X, v.Y, v.Z);
    }
}
