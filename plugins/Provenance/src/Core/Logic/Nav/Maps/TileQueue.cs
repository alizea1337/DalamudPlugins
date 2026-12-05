using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// The tiles of a zone still to be built, in the order they are wanted: the tile the character stands in, then ring
/// after ring round it (nearest by straight distance, ties in a fixed order), so the ground near the character is
/// ready first and the rest of the zone follows. Tiles a question is waiting for (<see cref="Urgent"/>) go before
/// all of them. Every tile is handed out once. Safe to use from several threads.
/// </summary>
public sealed class TileQueue
{
    private readonly object gate = new();
    private readonly HashSet<TileCoord> pending;
    private readonly Queue<TileCoord> urgent = new();
    private readonly HashSet<TileCoord> markedUrgent = new();
    private TileCoord[] order;
    private int next;
    private TileCoord focus;

    public TileQueue(IEnumerable<TileCoord> tiles, TileCoord focus)
    {
        pending = new HashSet<TileCoord>(tiles);
        this.focus = focus;
        order = Sorted(pending, focus);
    }

    /// <summary>How many tiles are still to be handed out.</summary>
    public int Count
    {
        get { lock (gate) return pending.Count; }
    }

    /// <summary>Whether the tile is still to be handed out.</summary>
    public bool IsPending(TileCoord tile)
    {
        lock (gate) return pending.Contains(tile);
    }

    /// <summary>The character is now in this tile: what is left goes out nearest to it first.</summary>
    public void Focus(TileCoord tile)
    {
        // Sorted outside the lock (it can take a millisecond or two in a big zone): the builders keep taking tiles
        // meanwhile, and a tile they take before the new order is put in is simply skipped by it.
        HashSet<TileCoord> left;
        lock (gate)
        {
            if (tile == focus) return;
            focus = tile;
            left = new HashSet<TileCoord>(pending);
        }
        var sorted = Sorted(left, tile);
        lock (gate)
        {
            if (focus != tile) return;
            order = sorted;
            next = 0;
        }
    }

    /// <summary>
    /// These tiles are wanted now, in this order, before any other. A tile already handed out or not part of the
    /// zone is left alone.
    /// </summary>
    public void Urgent(IEnumerable<TileCoord> tiles)
    {
        lock (gate)
            foreach (var tile in tiles)
                if (pending.Contains(tile) && markedUrgent.Add(tile)) urgent.Enqueue(tile);
    }

    /// <summary>The next tile to build; false when none is left.</summary>
    public bool TryTake(out TileCoord tile)
    {
        lock (gate)
        {
            if (urgent.TryDequeue(out tile))
            {
                markedUrgent.Remove(tile);
                pending.Remove(tile);
                return true;
            }
            while (next < order.Length)
            {
                tile = order[next++];
                if (pending.Remove(tile)) return true;
            }
            tile = default;
            return false;
        }
    }

    /// <summary>The tiles of <paramref name="zone"/> no more than <paramref name="radius"/> tiles away from <paramref name="centre"/> along either axis.</summary>
    public static HashSet<TileCoord> Near(IEnumerable<TileCoord> zone, TileCoord centre, int radius)
    {
        var near = new HashSet<TileCoord>();
        foreach (var tile in zone)
            if (Math.Abs(tile.X - centre.X) <= radius && Math.Abs(tile.Z - centre.Z) <= radius) near.Add(tile);
        return near;
    }

    private static TileCoord[] Sorted(HashSet<TileCoord> tiles, TileCoord centre)
    {
        var list = new TileCoord[tiles.Count];
        tiles.CopyTo(list);
        Array.Sort(list, (a, b) =>
        {
            var da = Distance(a, centre);
            var db = Distance(b, centre);
            if (da != db) return da.CompareTo(db);
            return a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.X.CompareTo(b.X);
        });
        return list;
    }

    private static long Distance(TileCoord a, TileCoord b)
    {
        long dx = a.X - b.X, dz = a.Z - b.Z;
        return dx * dx + dz * dz;
    }
}
