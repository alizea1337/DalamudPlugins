using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Air;

/// <summary>
/// The flight map's free space as plain arrays and the rules that work on them alone: what each stretch's bits mean,
/// when stretches of neighbouring columns join, which stretch lies across the top of water, and what is kept for a
/// set of points. One owner for these rules: <see cref="AirMapBuilder"/> and <see cref="AirMap"/> both use them, and
/// neither calls the other for them.
/// </summary>
internal static class AirPlaces
{
    /// <summary>The bits of a stretch: water below a water top, nothing closes it below, open sky, air paired above it across a water top.</summary>
    internal const uint WaterBit = 1, OpenBelowBit = 2, OpenAboveBit = 4, PairAboveBit = 8;

    /// <summary>The map's free space as plain arrays, before it becomes a map.</summary>
    internal sealed record Places(float MinX, float MinZ, int Width, int Depth, int[] First, ushort[] Low, ushort[] High, byte[] Flags);

    internal static int JoinSteps(AirSettings settings, float step)
        => (int)MathF.Ceiling(MathF.Max(0, settings.MinGap - 2 * settings.Margin) / step - 1e-3f);

    /// <summary>Whether two stretches (stored heights) overlap by at least <paramref name="join"/> steps.</summary>
    internal static bool Overlap(ushort lowA, ushort highA, ushort lowB, ushort highB, int join)
        => Math.Min(highA, highB) - Math.Max(lowA, lowB) >= join;

    /// <summary>
    /// The four columns beside a column (-1 off the grid), in the order every flood here walks them: -X, +X, -Z, +Z.
    /// </summary>
    internal static void Beside(int column, int width, int depth, Span<int> beside)
    {
        var x = column % width;
        beside[0] = x > 0 ? column - 1 : -1;
        beside[1] = x < width - 1 ? column + 1 : -1;
        beside[2] = column >= width ? column - width : -1;
        beside[3] = column < width * (depth - 1) ? column + width : -1;
    }

    /// <summary>
    /// The stretch across the top of water from <paramref name="place"/>: the air above water (place + 1), or the water
    /// below air (place - 1), or -1 where there is none. <paramref name="here"/> and <paramref name="below"/> are the
    /// bits of the place and of the one under it in its column (nothing when it is the column's first).
    /// </summary>
    internal static int Through(uint here, uint below, int place, bool first)
    {
        if ((here & WaterBit) != 0) return (here & PairAboveBit) != 0 ? place + 1 : -1;
        return !first && (below & PairAboveBit) != 0 ? place - 1 : -1;
    }

    /// <summary>
    /// Cuts the free space down to what hangs together with the places nearest to the given points, and the grid
    /// to what is left. A point takes the nearest place within the snapping reach whose free space is not a mere
    /// pocket (fewer places than <see cref="AirSettings.SnapRegion"/>). Among many points a stray one must not
    /// bring the whole outside of the zone with it (a node right under the zone's lid may have the sky over the
    /// lid nearest): a space is kept only when at least a twentieth as many points belong to it as to the space
    /// most points belong to.
    /// </summary>
    internal static Places Keep(Places all, IReadOnlyList<Vector3> near, AirSettings settings, float yLow, float step,
        Func<Vector3, Predicate<Vector3>>? reachableFrom = null)
    {
        var join = JoinSteps(settings, step);
        const int Kept = 1, Pocket = 2, FirstSpace = 3;
        var votes = new List<int>();
        int width = all.Width, depth = all.Depth;
        var cell = settings.Cell;
        // A number per place: 0 not looked at, Kept, Pocket, or the number of the space it belongs to (as many as there
        // are, so that a zone with hundreds of separate spaces keeps them all).
        var mark = new int[all.Low.Length];
        var stack = new Stack<(int Place, int Column)>();
        var flood = new List<int>();
        var candidates = new List<(float Distance, int Place, int Column, Vector3 Position)>();
        Span<int> beside = stackalloc int[4];
        var any = false;
        // Free places near the aetherytes and those a crystal reached, each counted once however many aetherytes it is near: for the failure's text.
        HashSet<int> nearby = new(), reached = new();
        foreach (var point in near)
        {
            candidates.Clear();
            int px = (int)MathF.Floor((point.X - all.MinX) / cell), pz = (int)MathF.Floor((point.Z - all.MinZ) / cell);
            var rings = (int)MathF.Ceiling(settings.SnapReach / cell);
            for (var z = Math.Max(0, pz - rings); z <= Math.Min(depth - 1, pz + rings); z++)
                for (var x = Math.Max(0, px - rings); x <= Math.Min(width - 1, px + rings); x++)
                {
                    float nearX = Math.Clamp(point.X, all.MinX + x * cell, all.MinX + (x + 1) * cell), nearZ = Math.Clamp(point.Z, all.MinZ + z * cell, all.MinZ + (z + 1) * cell);
                    var flat = (nearX - point.X) * (nearX - point.X) + (nearZ - point.Z) * (nearZ - point.Z);
                    if (flat > settings.SnapReach * settings.SnapReach) continue;
                    var column = z * width + x;
                    for (var i = all.First[column]; i < all.First[column + 1]; i++)
                    {
                        var y = Math.Clamp(point.Y, yLow + all.Low[i] * step, yLow + all.High[i] * step);
                        var distance = flat + (y - point.Y) * (y - point.Y);
                        if (distance <= settings.SnapReach * settings.SnapReach) candidates.Add((distance, i, column, new(nearX, y, nearZ)));
                    }
                }
            candidates.Sort(static (a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Place.CompareTo(b.Place));
            var reachable = reachableFrom?.Invoke(point);
            foreach (var candidate in candidates) nearby.Add(candidate.Place);
            foreach (var (_, seed, seedColumn, position) in candidates)
            {
                if (reachable != null && !reachable(position)) continue;
                reached.Add(seed);
                if (mark[seed] >= FirstSpace)
                {
                    votes[mark[seed] - FirstSpace]++;
                    break;
                }
                if (mark[seed] == Pocket) continue;
                // Everything that hangs together with this place, sideways and through the top of water.
                flood.Clear();
                mark[seed] = Pocket;
                stack.Push((seed, seedColumn));
                while (stack.Count > 0)
                {
                    var (place, at) = stack.Pop();
                    flood.Add(place);
                    var across = Through(all.Flags[place], place > all.First[at] ? all.Flags[place - 1] : 0u, place, place == all.First[at]);
                    if (across >= 0 && mark[across] == 0)
                    {
                        mark[across] = Pocket;
                        stack.Push((across, at));
                    }
                    Beside(at, width, depth, beside);
                    foreach (var next in beside)
                    {
                        if (next < 0) continue;
                        for (var i = all.First[next]; i < all.First[next + 1]; i++)
                        {
                            if (mark[i] != 0 || ((all.Flags[i] ^ all.Flags[place]) & WaterBit) != 0) continue;
                            if (!Overlap(all.Low[i], all.High[i], all.Low[place], all.High[place], join)) continue;
                            mark[i] = Pocket;
                            stack.Push((i, next));
                        }
                    }
                }
                if (flood.Count < settings.SnapRegion) continue;
                // A space of its own, numbered.
                var space = FirstSpace + votes.Count;
                votes.Add(1);
                foreach (var place in flood) mark[place] = space;
                any = true;
                break;
            }
        }
        if (!any)
        {
            if (reachableFrom != null)
            {
                var why = reached.Count > 0 ? string.Create(CultureInfo.InvariantCulture, $", all in pockets of fewer than {settings.SnapRegion} places.") : ".";
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                    $"No flight region can be reached from the zone's aetherytes: {near.Count} aetheryte(s), {nearby.Count} free place(s) within {settings.SnapReach} yalms of them, {reached.Count} of them reached from a crystal without passing through anything solid{why}"));
            }
            return all;
        }
        var most = 0;
        foreach (var vote in votes) most = Math.Max(most, vote);
        for (var i = 0; i < mark.Length; i++)
            if (mark[i] >= FirstSpace) mark[i] = votes[mark[i] - FirstSpace] * 20 >= most ? Kept : Pocket;

        int minX = width, minZ = depth, maxX = -1, maxZ = -1, count = 0;
        for (var column = 0; column < width * depth; column++)
            for (var i = all.First[column]; i < all.First[column + 1]; i++)
            {
                if (mark[i] != Kept) continue;
                count++;
                minX = Math.Min(minX, column % width);
                maxX = Math.Max(maxX, column % width);
                minZ = Math.Min(minZ, column / width);
                maxZ = Math.Max(maxZ, column / width);
            }
        int keptWidth = maxX - minX + 1, keptDepth = maxZ - minZ + 1;
        var first = new int[keptWidth * keptDepth + 1];
        var low = new ushort[count];
        var high = new ushort[count];
        var flags = new byte[count];
        var filled = 0;
        for (var z = 0; z < keptDepth; z++)
            for (var x = 0; x < keptWidth; x++)
            {
                first[z * keptWidth + x] = filled;
                var column = (z + minZ) * width + x + minX;
                for (var i = all.First[column]; i < all.First[column + 1]; i++)
                {
                    if (mark[i] != Kept) continue;
                    low[filled] = all.Low[i];
                    high[filled] = all.High[i];
                    flags[filled++] = all.Flags[i];
                }
            }
        first[^1] = filled;
        return new Places(all.MinX + minX * cell, all.MinZ + minZ * cell, keptWidth, keptDepth, first, low, high, flags);
    }
}
