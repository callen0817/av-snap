using System;
using System.Collections.Generic;
using AV.Snap.Revit.Core.Models;

namespace AV.Snap.Revit.Core.Engine
{
    /// <summary>
    /// Fast uniform 3D spatial hash grid for bounded-radius nearest-neighbor queries and voxel downsampling.
    /// Zero external dependencies, deterministic, and safe across .NET Framework 4.8, .NET 8, and .NET 10.
    /// </summary>
    internal sealed class SpatialHashGrid3D
    {
        private readonly double _cellSize;
        private readonly double _invCellSize;
        private readonly Dictionary<long, List<int>> _buckets;
        private readonly IReadOnlyList<Vec3> _points;

        public SpatialHashGrid3D(IReadOnlyList<Vec3> points, double cellSize)
        {
            if (cellSize <= 1e-6) throw new ArgumentOutOfRangeException(nameof(cellSize));
            _points = points ?? throw new ArgumentNullException(nameof(points));
            _cellSize = cellSize;
            _invCellSize = 1.0 / cellSize;
            _buckets = new Dictionary<long, List<int>>(System.Math.Max(16, points.Count / 2));

            for (int i = 0; i < points.Count; i++)
            {
                Vec3 p = points[i];
                long key = PackKey(ToCell(p.X), ToCell(p.Y), ToCell(p.Z));
                if (!_buckets.TryGetValue(key, out List<int>? list))
                {
                    list = new List<int>(4);
                    _buckets[key] = list;
                }
                list.Add(i);
            }
        }

        public bool TryFindNearest(Vec3 query, double maxRadius, out int nearestIndex, out double nearestDistanceSquared)
        {
            nearestIndex = -1;
            nearestDistanceSquared = maxRadius * maxRadius;

            int searchCells = (int)System.Math.Ceiling(maxRadius * _invCellSize);
            if (searchCells > 4) searchCells = 4;

            int cx = ToCell(query.X);
            int cy = ToCell(query.Y);
            int cz = ToCell(query.Z);

            for (int dx = -searchCells; dx <= searchCells; dx++)
            {
                for (int dy = -searchCells; dy <= searchCells; dy++)
                {
                    for (int dz = -searchCells; dz <= searchCells; dz++)
                    {
                        long key = PackKey(cx + dx, cy + dy, cz + dz);
                        if (!_buckets.TryGetValue(key, out List<int>? list)) continue;

                        for (int i = 0; i < list.Count; i++)
                        {
                            int idx = list[i];
                            double d2 = Vec3.DistanceSquared(query, _points[idx]);
                            if (d2 < nearestDistanceSquared)
                            {
                                nearestDistanceSquared = d2;
                                nearestIndex = idx;
                            }
                        }
                    }
                }
            }

            return nearestIndex >= 0;
        }

        private int ToCell(double coord) => (int)System.Math.Floor(coord * _invCellSize);

        private static long PackKey(int x, int y, int z)
        {
            // 21 bits per signed axis (~ +/- 1,000,000 cells per axis)
            const long mask = 0x1FFFFFL;
            long lx = ((long)x) & mask;
            long ly = ((long)y) & mask;
            long lz = ((long)z) & mask;
            return (lx << 42) | (ly << 21) | lz;
        }

        public static List<Vec3> VoxelDownsample(IReadOnlyList<Vec3> points, double voxelSize, int maxPoints)
        {
            if (points.Count == 0) return new List<Vec3>();
            double inv = 1.0 / System.Math.Max(1e-4, voxelSize);
            var sums = new Dictionary<long, (double sx, double sy, double sz, int count)>(System.Math.Min(points.Count, maxPoints * 2));

            for (int i = 0; i < points.Count; i++)
            {
                Vec3 p = points[i];
                if (!p.IsFinite) continue;
                int ix = (int)System.Math.Floor(p.X * inv);
                int iy = (int)System.Math.Floor(p.Y * inv);
                int iz = (int)System.Math.Floor(p.Z * inv);
                long key = PackKey(ix, iy, iz);

                if (sums.TryGetValue(key, out var acc))
                {
                    sums[key] = (acc.sx + p.X, acc.sy + p.Y, acc.sz + p.Z, acc.count + 1);
                }
                else
                {
                    sums[key] = (p.X, p.Y, p.Z, 1);
                }
            }

            var result = new List<Vec3>(sums.Count);
            foreach (var kv in sums)
            {
                var v = kv.Value;
                result.Add(new Vec3(v.sx / v.count, v.sy / v.count, v.sz / v.count));
            }

            if (result.Count > maxPoints)
            {
                result = UniformSubsample(result, maxPoints);
            }

            return result;
        }

        public static List<Vec3> UniformSubsample(IReadOnlyList<Vec3> points, int maxPoints)
        {
            if (points.Count <= maxPoints)
            {
                var copy = new List<Vec3>(points.Count);
                for (int i = 0; i < points.Count; i++) copy.Add(points[i]);
                return copy;
            }

            var sampled = new List<Vec3>(maxPoints);
            double stride = (double)points.Count / maxPoints;
            for (int i = 0; i < maxPoints; i++)
            {
                int idx = (int)System.Math.Floor(i * stride);
                if (idx >= points.Count) idx = points.Count - 1;
                sampled.Add(points[idx]);
            }
            return sampled;
        }
    }
}
