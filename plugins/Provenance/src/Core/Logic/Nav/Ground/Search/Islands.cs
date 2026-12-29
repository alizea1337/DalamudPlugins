using System;
using System.Collections.Generic;
using DotRecast.Detour;

namespace Provenance.Core.Logic.Nav.Ground.Search;

/// <summary>
/// The pieces of ground one can walk about on without a link, and the links between them: says at once that there is no way, where a search
/// would have to look at everything within reach first. Read from the map as it is; any change of a tile makes a new one necessary.
/// </summary>
internal sealed class Islands
{
    private readonly DtNavMesh mesh;
    /// <summary>Where each tile's polygons start in <see cref="joined"/>.</summary>
    private readonly int[] first;
    /// <summary>By polygon: one it is joined to with a lower number, and so on down to the island's lowest, which is the island's name; -1 for no ground.</summary>
    private readonly int[] joined;
    /// <summary>By island: the links that land on it from another one.</summary>
    private readonly Dictionary<int, List<(int From, long Link)>> landings = new();

    public Islands(DtNavMesh mesh)
    {
        this.mesh = mesh;
        first = new int[mesh.GetMaxTiles() + 1];
        for (var index = 0; index + 1 < first.Length; index++) first[index + 1] = first[index] + (mesh.GetTile(index)?.data?.header?.polyCount ?? 0);
        joined = new int[first[^1]];
        for (var index = 0; index + 1 < first.Length; index++)
            for (var p = first[index]; p < first[index + 1]; p++) joined[p] = TileViewBuilder.Usable(mesh.GetTile(index).data.polys[p - first[index]]) ? p : -1;
        // Tile by tile in the order they lie in memory: following the ground from polygon to polygon takes several times as long.
        for (var index = 0; index + 1 < first.Length; index++)
            for (var p = first[index]; p < first[index + 1]; p++)
                if (joined[p] >= 0) Join(mesh.GetTile(index), first[index], p);
        for (var p = 0; p < joined.Length; p++) if (joined[p] >= 0) joined[p] = joined[joined[p]];
        for (var index = 0; index + 1 < first.Length; index++)
            if (mesh.GetTile(index)?.data?.offMeshCons is { } links) AddLinks(index, links);
    }

    private int Number(long reference)
    {
        DtDetour.DecodePolyId(reference, out _, out var index, out var polygon);
        return joined[first[index] + polygon];
    }

    /// <summary>Joins a polygon to its neighbours: inside the tile those it names, beyond the border those Detour linked it to.</summary>
    private void Join(DtMeshTile tile, int start, int p)
    {
        var poly = tile.data.polys[p - start];
        var border = false;
        for (var edge = 0; edge < poly.vertCount; edge++)
        {
            var next = poly.neis[edge];
            if ((next & DtDetour.DT_EXT_LINK) != 0) border = true;
            else if (next != 0 && start + next - 1 is var other && other < p && joined[other] >= 0) Join(p, other);
        }
        if (!border) return;
        for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
        {
            if (tile.links[k].refs == 0) continue;
            DtDetour.DecodePolyId(tile.links[k].refs, out _, out var index, out var polygon);
            if (first[index] + polygon is var other && joined[other] >= 0) Join(p, other);
        }
    }

    private void Join(int a, int b)
    {
        (a, b) = (Lowest(a), Lowest(b));
        joined[Math.Max(a, b)] = Math.Min(a, b);
    }

    private int Lowest(int p)
    {
        while (joined[p] != p) p = joined[p] = joined[joined[p]];
        return p;
    }

    private void AddLinks(int index, DtOffMeshConnection[] links)
    {
        var tile = mesh.GetTile(index);
        foreach (var link in links)
        {
            int from = -1, to = -1;
            for (var k = tile.data.polys[link.poly].firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
                if (tile.links[k].refs != 0)
                {
                    if (tile.links[k].edge == 0) from = Number(tile.links[k].refs);
                    else to = Number(tile.links[k].refs);
                }
            if (from < 0 || to < 0 || from == to) continue;
            var reference = mesh.GetPolyRefBase(tile) | (uint)link.poly;
            Add(from, to, reference);
            if ((link.flags & DtDetour.DT_OFFMESH_CON_BIDIR) != 0) Add(to, from, reference);
        }

        void Add(int from, int to, long link)
        {
            if (!landings.TryGetValue(to, out var list)) landings.Add(to, list = new());
            list.Add((from, link));
        }
    }

    /// <summary>Whether a way from one polygon to the other can be, over the links the filter lets through.</summary>
    public bool Joined(long from, long to, IDtQueryFilter filter)
    {
        int start = Number(from), goal = Number(to);
        if (start == goal) return true;
        var seen = new HashSet<int> { goal };
        var open = new Stack<int>();
        open.Push(goal);
        while (open.TryPop(out var at))
        {
            if (!landings.TryGetValue(at, out var onto)) continue;
            foreach (var (before, link) in onto)
            {
                if (seen.Contains(before)) continue;
                mesh.GetTileAndPolyByRefUnsafe(link, out var tile, out var poly);
                if (!filter.PassFilter(link, tile, poly)) continue;
                if (before == start) return true;
                seen.Add(before);
                open.Push(before);
            }
        }
        return false;
    }
}
