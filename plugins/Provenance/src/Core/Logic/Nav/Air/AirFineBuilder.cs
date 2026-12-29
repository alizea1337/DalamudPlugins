using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;

namespace Provenance.Core.Logic.Nav.Air;

/// <summary>
/// Makes the flight map's small columns (<see cref="AirFine"/>), after the map itself is cut down to what is kept: piece by piece of the zone,
/// in the same room, so that the memory it takes stays small however big the zone is. A piece is what <see cref="AirMapBuilder"/> does
/// for a whole zone, and only where it can gain anything. Its grid lies half a body to the side of the small columns, so that a small
/// column with that half on either side is a whole number of the grid's cells: at a yalm and half a yalm just two.
/// </summary>
internal sealed class AirFineBuilder
{
    /// <summary>Columns of the map along one side of a piece.</summary>
    private const int Piece = 128;

    private readonly ZoneScene scene;
    private readonly AirSettings settings, level;
    private readonly AirPlaces.Places map;
    private readonly bool[] rough;
    private readonly float yLow, step, cell;
    private readonly ushort top;
    private readonly int side, window, across, small, gain, least, join, reach;

    // Room for one piece, used again for the next.
    private readonly AirMapBuilder.SpanGrid solid;
    private AirMapBuilder.SpanGrid? water;
    private readonly AirMapBuilder.FreeSet free, byX, byZ;
    private AirMapBuilder.FreeSet one = new(1, 64), other = new(1, 64);
    private Vector3[] corners = [];
    private readonly List<int> touching = [];
    private readonly AirBuildStats stats = new();

    // The piece's stretches, small column by small column, and what each hangs on: a place of the map's own free space it borders on, or
    // Reached: only others of the piece, or its edge.
    private const int Reached = -1, Dropped = -2;
    private readonly int[] first;
    private readonly List<ushort> low = [], high = [];
    private readonly List<bool> wet = [];
    private readonly List<int> hangs = [];
    private List<(int Stretch, int Column)> line = [], next = [];

    /// <param name="rough">Per column of <paramref name="map"/> whether small columns can gain anything there.</param>
    public static AirFine? Build(ZoneScene scene, AirSettings settings, AirPlaces.Places map, bool[] rough, float yLow, float step, ushort top, CancellationToken cancel)
        => new AirFineBuilder(scene, settings, map, rough, yLow, step, top).Build(cancel);

    private AirFineBuilder(ZoneScene scene, AirSettings settings, AirPlaces.Places map, bool[] rough, float yLow, float step, ushort top)
    {
        (this.scene, this.settings, this.map, this.rough, this.yLow, this.step, this.top) = (scene, settings, map, rough, yLow, step, top);
        level = settings with { MinGap = settings.FineGap };
        side = (int)MathF.Round(settings.Cell / settings.Fine);
        cell = settings.Cell / side;
        window = (int)MathF.Ceiling((cell + 2 * settings.HalfWidth) / cell - 1e-3f);
        small = Piece * side;
        across = small + window - 1;
        gain = (int)(settings.FineGain / step);
        least = (int)MathF.Ceiling(MathF.Max(0, settings.FineGap - settings.FineMargin - settings.Margin) / step - 1e-3f);
        join = AirPlaces.JoinSteps(settings, step);
        reach = (int)MathF.Ceiling(settings.FineReach / settings.Fine);
        solid = new AirMapBuilder.SpanGrid(across * across, ground: true) { Wanted = new bool[across * across] };
        free = new(across * across, 1 << 15);
        byX = new(across * across, 1 << 15);
        byZ = new(across * across, 1 << 15);
        first = new int[small * small + 1];
    }

    private AirFine? Build(CancellationToken cancel)
    {
        var blockOf = new int[map.Width * map.Depth];
        Array.Fill(blockOf, -1);
        Joined<int> starts = new();
        Joined<byte> offsets = new();
        Joined<ushort> lows = new(), highs = new();
        Joined<bool> wets = new();
        Joined<int> homes = new();
        List<int> start = [];
        List<byte> offset = [];
        List<ushort> lowHere = [], highHere = [];
        List<bool> wetHere = [];
        List<int> homeHere = [];
        for (var pz = 0; pz < map.Depth; pz += Piece)
            for (var px = 0; px < map.Width; px += Piece)
            {
                cancel.ThrowIfCancellationRequested();
                if (!Want(px, pz)) continue;
                FreeIn(px, pz, cancel);
                Stretches(px, pz);
                Spread(px, pz);

                start.Clear();
                offset.Clear();
                lowHere.Clear();
                highHere.Clear();
                wetHere.Clear();
                homeHere.Clear();
                for (var z = 0; z < Math.Min(Piece, map.Depth - pz); z++)
                    for (var x = 0; x < Math.Min(Piece, map.Width - px); x++)
                    {
                        var begin = lowHere.Count;
                        for (var k = 0; k < side * side; k++)
                        {
                            offset.Add((byte)(lowHere.Count - begin));
                            var at = (z * side + k / side) * small + x * side + k % side;
                            for (var i = first[at]; i < first[at + 1] && lowHere.Count - begin < byte.MaxValue; i++)
                            {
                                if (hangs[i] == Dropped) continue;
                                lowHere.Add(low[i]);
                                highHere.Add(high[i]);
                                wetHere.Add(wet[i]);
                                homeHere.Add(hangs[i]);
                            }
                        }
                        if (lowHere.Count == begin) offset.RemoveRange(offset.Count - side * side, side * side);
                        else
                        {
                            blockOf[(pz + z) * map.Width + px + x] = starts.Count + start.Count;
                            start.Add(lows.Count + begin);
                        }
                    }
                starts.Add(start);
                offsets.Add(offset);
                lows.Add(lowHere);
                highs.Add(highHere);
                wets.Add(wetHere);
                homes.Add(homeHere);
            }
        if (lows.Count == 0) return null;
        starts.Add([lows.Count]);
        var fine = new AirFine(side, blockOf, starts.All(), offsets.All(), lows.All(), highs.All(), wets.All()) { Home = homes.All() };
        fine.Hang(map, join, reach);
        return fine.Hung();
    }

    /// <summary>Marks the cells of the piece's grid its rough columns look at; false when it has none.</summary>
    private bool Want(int px, int pz)
    {
        Array.Clear(solid.Wanted!);
        var any = false;
        for (var z = 0; z < Math.Min(Piece, map.Depth - pz); z++)
            for (var x = 0; x < Math.Min(Piece, map.Width - px); x++)
            {
                if (!rough[(pz + z) * map.Width + px + x]) continue;
                any = true;
                for (var row = z * side; row < z * side + side + window - 1; row++) Array.Fill(solid.Wanted!, true, row * across + x * side, side + window - 1);
            }
        return any;
    }

    /// <summary>What is free in each of the piece's small columns with half a body on either side, as plain heights (<see cref="byZ"/>).</summary>
    private void FreeIn(int px, int pz, CancellationToken cancel)
    {
        float minX = map.MinX + px * settings.Cell - settings.HalfWidth, minZ = map.MinZ + pz * settings.Cell - settings.HalfWidth;
        solid.Clear();
        water?.Clear();
        var raster = new AirMapBuilder.Raster(minX, minZ, across, across, cell);
        scene.InstancesTouching(raster.Bounds, touching);
        AirMapBuilder.Rasterise(scene, touching, raster, solid, ref water, ref corners, stats, cancel);
        free.Clear();
        AirMapBuilder.Classify(solid, level, stats, across, -1, free);
        Window(free, byX, 1, across);
        Window(byX, byZ, across, small);
    }

    /// <summary>The piece's stretches as the map stores them, those that reach further than the map's own.</summary>
    private void Stretches(int px, int pz)
    {
        low.Clear();
        high.Clear();
        wet.Clear();
        hangs.Clear();
        for (var at = 0; at < small * small; at++)
        {
            first[at] = low.Count;
            int x = at % small, z = at / small, cx = px + x / side, cz = pz + z / side, grid = z * across + x;
            if (cx >= map.Width || cz >= map.Depth || !rough[cz * map.Width + cx]) continue;
            for (var i = byZ.First[grid]; i < byZ.First[grid + 1]; i++)
            {
                float floor = byZ.Lo[i], ceiling = byZ.Hi[i];
                var overDivable = false;
                if (water != null && !Dry(x, z, ref floor, ceiling, out overDivable)) continue;
                int lo = 0, hi = top;
                if (!float.IsNegativeInfinity(floor)) lo = Math.Max(0, (int)MathF.Ceiling((floor + settings.FineMargin - yLow) / step));
                if (!float.IsPositiveInfinity(ceiling)) hi = Math.Min(top, (int)MathF.Floor((ceiling - settings.Margin - yLow) / step));
                if (hi - lo < least || !Gains(cz * map.Width + cx, ref lo, ref hi)) continue;
                low.Add((ushort)lo);
                high.Add((ushort)hi);
                wet.Add(overDivable);
                hangs.Add(Dropped);
            }
        }
        first[small * small] = low.Count;
    }

    /// <summary>
    /// Keeps the stretches that hang together, within the piece and near enough, with the map's own free space or with the piece's edge, where
    /// the next piece may go on. The rest (what lies under the ground, mostly) is dropped here already: there is more of it than of what is kept.
    /// </summary>
    private void Spread(int px, int pz)
    {
        line.Clear();
        Span<int> columns = stackalloc int[5];
        for (var at = 0; at < small * small; at++)
        {
            if (first[at] == first[at + 1]) continue;
            int x = at % small, z = at / small;
            var beside = columns[..AirFine.Columns(side, map.Width, map.Depth, px * side + x, pz * side + z, columns)];
            var edge = x == 0 || z == 0 || x == small - 1 || z == small - 1;
            for (var i = first[at]; i < first[at + 1]; i++)
            {
                var home = AirFine.Beside(map, beside, low[i], high[i], join);
                if (home < 0 && !edge) continue;
                hangs[i] = home < 0 ? Reached : home;
                line.Add((i, at));
            }
        }
        for (var far = 0; far < reach && line.Count > 0; far++, (line, next) = (next, line))
        {
            next.Clear();
            foreach (var (stretch, column) in line)
                for (var turn = 0; turn < 4; turn++)
                {
                    int x = column % small + (turn == 0 ? -1 : turn == 1 ? 1 : 0), z = column / small + (turn == 2 ? -1 : turn == 3 ? 1 : 0);
                    if (x < 0 || z < 0 || x >= small || z >= small) continue;
                    var at = z * small + x;
                    for (var i = first[at]; i < first[at + 1]; i++)
                    {
                        if (hangs[i] != Dropped || !AirPlaces.Overlap(low[i], high[i], low[stretch], high[stretch], join)) continue;
                        hangs[i] = Reached;
                        next.Add((i, at));
                    }
                }
        }
    }

    /// <summary>
    /// Whether a stretch reaches further than the column's own free space by more than <see cref="AirSettings.FineGain"/>. One that does is
    /// stretched over all of that free space it meets: what is free in the whole column is free in every part of it.
    /// </summary>
    private bool Gains(int column, ref int lo, ref int hi)
    {
        int from = lo, to = hi;
        for (var i = map.First[column]; i < map.First[column + 1]; i++)
        {
            if ((map.Flags[i] & AirPlaces.WaterBit) != 0 || map.Low[i] > to || map.High[i] < from) continue;
            if (from >= map.Low[i] - gain && to <= map.High[i] + gain) return false;
            lo = Math.Min(lo, map.Low[i]);
            hi = Math.Max(hi, map.High[i]);
        }
        return true;
    }

    /// <summary>
    /// Cuts a stretch back to the air over the highest water anywhere the small column looks at; false where the stretch lies under a water's
    /// top, as water or as something nobody can tell from it.
    /// </summary>
    /// <param name="overDivable">The water is as deep as the map itself wants it to dive into (<see cref="AirSettings.MinGap"/>): beside a pillar in a shallow one the answer is the same as in the open.</param>
    private bool Dry(int x, int z, ref float floor, float ceiling, out bool overDivable)
    {
        overDivable = false;
        var bed = floor;
        for (var rz = z; rz < z + window; rz++)
            for (var rx = x; rx < x + window; rx++)
                for (var s = water!.Head[rz * across + rx]; s >= 0; s = water.Pool[s].Next)
                {
                    if (water.Pool[s].Hi <= floor) continue;
                    if (water.Pool[s].Hi >= ceiling) return false;
                    floor = water.Pool[s].Hi;
                    overDivable = water.Pool[s].Lo - bed >= settings.MinGap;
                }
        return true;
    }

    /// <summary>
    /// What is free in all of <see cref="window"/> cells in a row from each on, along X (<paramref name="stride"/> 1) or along Z, for the first
    /// <paramref name="rows"/> rows.
    /// </summary>
    private void Window(AirMapBuilder.FreeSet from, AirMapBuilder.FreeSet into, int stride, int rows)
    {
        into.Clear();
        for (var at = 0; at < across * across; at++)
        {
            into.First[at] = into.Count;
            if (at % across >= small || at / across >= rows) continue;
            float lo = float.NegativeInfinity, hi = float.PositiveInfinity;
            var single = true;
            for (var k = 0; k < window && single; k++)
            {
                var stretch = from.First[at + k * stride];
                single = from.First[at + k * stride + 1] - stretch == 1;
                if (single) (lo, hi) = (MathF.Max(lo, from.Lo[stretch]), MathF.Min(hi, from.Hi[stretch]));
            }
            if (single)
            {
                if (lo < hi) into.Add(lo, hi);
                continue;
            }
            one.Clear();
            one.Add(float.NegativeInfinity, float.PositiveInfinity);
            for (var k = 0; k < window && one.Count > 0; k++)
            {
                other.Clear();
                AirMapBuilder.Meet(one, 0, one.Count, from, from.First[at + k * stride], from.First[at + k * stride + 1], other);
                (one, other) = (other, one);
            }
            for (var i = 0; i < one.Count; i++) into.Add(one.Lo[i], one.Hi[i]);
        }
        into.First[across * across] = into.Count;
    }

    /// <summary>A long list put together from parts, each kept at its own size: a list that doubles as it grows leaves twice its size behind.</summary>
    private sealed class Joined<T>
    {
        private readonly List<T[]> parts = [];
        public int Count { get; private set; }

        public void Add(List<T> part)
        {
            parts.Add(part.ToArray());
            Count += part.Count;
        }

        public T[] All()
        {
            var all = new T[Count];
            var at = 0;
            foreach (var part in parts)
            {
                part.CopyTo(all, at);
                at += part.Length;
            }
            parts.Clear();
            return all;
        }
    }
}
