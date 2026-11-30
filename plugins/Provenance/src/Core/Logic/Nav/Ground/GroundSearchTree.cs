using System;
using DotRecast.Core.Numerics;
using DotRecast.Detour;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>
/// The search tree over a tile's polygons (Detour's bounding-volume tree), built again from the polygons alone. It is
/// a third of a tile's bytes and follows wholly from the rest, so a saved tile leaves it out and builds it on reading
/// (<see cref="GroundTile.ToBytes"/>). The bounds per polygon follow Detour's <c>createBVTree</c> (zlib, Mikko Mononen;
/// DotRecast keeps its port private): the polygon's corners and its detail vertices, in cells from the tile's corner;
/// the tree itself is DotRecast's own <see cref="DtNavMeshBuilder.Subdivide"/>.
/// </summary>
internal static class GroundSearchTree
{
    /// <summary>The tree for the tile's polygons; null for a tile without polygons.</summary>
    /// <param name="cellHeight">The tile's cell height (<see cref="GroundSettings.CellHeight"/>).</param>
    public static DtBVNode[]? Build(DtMeshData data, float cellHeight)
    {
        // Detour indexes only the floor polygons. Jump and drop connections are appended after them.
        var count = data.header.offMeshBase;
        if (count == 0) return null;
        var quant = data.header.bvQuantFactor;
        var origin = data.header.bmin;
        var items = new DtBVItem[count];
        var lifted = new float[3];
        for (var p = 0; p < count; p++)
        {
            var poly = data.polys[p];
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            void Take(float[] verts, int at)
            {
                minX = MathF.Min(minX, verts[at]);
                minY = MathF.Min(minY, verts[at + 1]);
                minZ = MathF.Min(minZ, verts[at + 2]);
                maxX = MathF.Max(maxX, verts[at]);
                maxY = MathF.Max(maxY, verts[at + 1]);
                maxZ = MathF.Max(maxZ, verts[at + 2]);
            }
            // Recast's detail mesh holds the polygon's corners too, lifted by one cell height as it moves them into the
            // world (rcBuildPolyMeshDetail: orig + ch); Detour's tree takes their bounds from there. Worked out the same
            // way, float for float: the corner's height in cells, times the cell height, plus the corner of the tile and one cell.
            for (var v = 0; v < poly.vertCount; v++)
            {
                var at = poly.verts[v] * 3;
                var cells = (int)MathF.Round((data.verts[at + 1] - origin.Y) / cellHeight);
                lifted[0] = data.verts[at];
                lifted[1] = cells * cellHeight + (origin.Y + cellHeight);
                lifted[2] = data.verts[at + 2];
                Take(lifted, 0);
            }
            if (data.detailMeshes != null && p < data.detailMeshes.Length)
            {
                var detail = data.detailMeshes[p];
                for (var v = 0; v < detail.vertCount; v++) Take(data.detailVerts, (detail.vertBase + v) * 3);
            }
            items[p] = new DtBVItem
            {
                i = p,
                bmin = new RcVec3i(Cell(minX, origin.X, quant), Cell(minY, origin.Y, quant), Cell(minZ, origin.Z, quant)),
                bmax = new RcVec3i(Cell(maxX, origin.X, quant), Cell(maxY, origin.Y, quant), Cell(maxZ, origin.Z, quant)),
            };
        }
        var nodes = new DtBVNode[count * 2];
        for (var i = 0; i < nodes.Length; i++) nodes[i] = new DtBVNode();
        var used = DtNavMeshBuilder.Subdivide(items, count, 0, count, 0, nodes);
        return nodes.AsSpan(0, used).ToArray();
    }

    private static int Cell(float value, float origin, float quant) => Math.Clamp((int)((value - origin) * quant), 0, 0xffff);

    /// <summary>Whether two trees are the same node for node.</summary>
    public static bool Same(DtBVNode[] a, int aCount, DtBVNode[] b)
    {
        if (aCount != b.Length) return false;
        for (var i = 0; i < aCount; i++)
            if (a[i].bmin != b[i].bmin || a[i].bmax != b[i].bmax || a[i].i != b[i].i) return false;
        return true;
    }
}
