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
    /// <summary>By tile and polygon: the island's number, or 0 for no ground.</summary>
    private readonly int[]?[] numbers;
    /// <summary>By island: the links that land on it from another one.</summary>
    private readonly Dictionary<int, List<(int From, long Link)>> landings = new();

    public Islands(DtNavMesh mesh)
    {
        this.mesh = mesh;
        numbers = new int[mesh.GetMaxTiles()][];
        var open = new Stack<long>();
        var count = 0;
        for (var index = 0; index < numbers.Length; index++)
        {
            var tile = mesh.GetTile(index);
            if (tile?.data?.header == null) continue;
            var own = mesh.GetPolyRefBase(tile);
            for (var p = 0; p < tile.data.header.polyCount; p++)
            {
                if (!TileViewBuilder.Usable(tile.data.polys[p]) || Of(index)[p] != 0) continue;
                numbers[index]![p] = ++count;
                open.Push(own | (uint)p);
                while (open.TryPop(out var at)) Spread(at, count, open);
            }
        }
        for (var index = 0; index < numbers.Length; index++)
            if (mesh.GetTile(index)?.data?.offMeshCons is { } links) AddLinks(index, links);
    }

    private int[] Of(int index) => numbers[index] ??= new int[mesh.GetTile(index).data.header.polyCount];

    private int Number(long reference)
    {
        DtDetour.DecodePolyId(reference, out _, out var index, out var polygon);
        return numbers[index] is { } known ? known[polygon] : 0;
    }

    private void Spread(long from, int island, Stack<long> open)
    {
        mesh.GetTileAndPolyByRefUnsafe(from, out var tile, out var poly);
        for (var k = poly.firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
        {
            var next = tile.links[k].refs;
            if (next == 0) continue;
            DtDetour.DecodePolyId(next, out _, out var index, out var polygon);
            if (Of(index)[polygon] != 0 || !TileViewBuilder.Usable(mesh.GetTile(index).data.polys[polygon])) continue;
            numbers[index]![polygon] = island;
            open.Push(next);
        }
    }

    private void AddLinks(int index, DtOffMeshConnection[] links)
    {
        var tile = mesh.GetTile(index);
        foreach (var link in links)
        {
            int from = 0, to = 0;
            for (var k = tile.data.polys[link.poly].firstLink; k != DtDetour.DT_NULL_LINK; k = tile.links[k].next)
                if (tile.links[k].refs != 0)
                {
                    if (tile.links[k].edge == 0) from = Number(tile.links[k].refs);
                    else to = Number(tile.links[k].refs);
                }
            if (from == 0 || to == 0 || from == to) continue;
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
