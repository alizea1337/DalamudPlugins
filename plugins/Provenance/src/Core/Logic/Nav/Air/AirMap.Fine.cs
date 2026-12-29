using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Air;

/// <summary>
/// Where a search may use the small columns: everywhere, nowhere (the default), or only near its two ends, so that a long way stays as quick
/// to find as on the map alone and keeps the map's wider distance from walls wherever it is flown at full speed. What the trip then asks of
/// its own (a bow, a cut corner, a raised height: <see cref="AirMap.Clear"/>, <see cref="AirMap.FreeAbove"/>) is answered with them everywhere,
/// so it may bring a way as near as half a body to something also far from its ends.
/// </summary>
internal readonly record struct FineUse(bool Everywhere, bool AtEnds, Vector2 From, Vector2 To)
{
    /// <summary>How near an end is, in yalms across.</summary>
    private const float Reach = 32f;

    public static readonly FineUse All = new(true, false, default, default);
    public static FineUse Near(Vector3 from, Vector3 to) => new(false, true, new(from.X, from.Z), new(to.X, to.Z));

    public bool At(float x, float z)
        => Everywhere || AtEnds && (Vector2.DistanceSquared(new(x, z), From) <= Reach * Reach || Vector2.DistanceSquared(new(x, z), To) <= Reach * Reach);
}

public sealed partial class AirMap
{
    /// <summary>One step to a place beside another, at least one of the two in a small column, and the heights they share.</summary>
    internal readonly record struct FineStep(int Place, int Column, float Low, float High);

    /// <summary>
    /// The small columns; null where the map has none. A place in one is numbered on from the map's own places (<see cref="PlaceCount"/>), its
    /// column by its place on the grid of small columns over the whole map.
    /// </summary>
    internal readonly AirFine? Fine;

    /// <summary>How many stretches of free space the small columns add.</summary>
    public int FineCount => Fine?.Count ?? 0;

    /// <summary>
    /// How far over a point a small column is still taken for it, in yalms: enough for the highest ground of a steep slope beside a point a
    /// yalm over it, less than over an awning a character stands under.
    /// </summary>
    private const float FineRise = 2.5f;

    /// <summary>Whether this is <paramref name="whole"/> itself, or the same map from before its small columns were made (<see cref="AirMapBuilder"/>).</summary>
    internal bool IsPartOf(AirMap whole) => ReferenceEquals(Low, whole.Low);

    internal bool IsFine(int place) => place >= Low.Length;

    /// <summary>The map's own place a place hangs together with: itself, unless it lies in a small column.</summary>
    private int HomeOf(int place) => place < Low.Length ? place : Fine!.Home[place - Low.Length];

    internal int PartAtPlace(int place) => PartOf[HomeOf(place)];

    /// <summary>The middle of a place's column (of either level).</summary>
    internal Vector2 CentreOf(int place, int column)
    {
        if (!IsFine(place)) return new(CentreX(column % Width), CentreZ(column / Width));
        int wide = Width * Fine!.Side;
        return new(OriginX + (column % wide + 0.5f) * CellSize / Fine.Side, OriginZ + (column / wide + 0.5f) * CellSize / Fine.Side);
    }

    /// <summary>
    /// Whether a search may step into a place. Asked with the middle of the map's own column, as a line over it is (<see cref="Along"/>): a
    /// small column the search takes and its line check refuses would undo all the smoothing of the way (<see cref="AirSearch"/>).
    /// </summary>
    internal bool Allows(in FineUse use, int place, int column)
    {
        if (!IsFine(place)) return true;
        var (side, wide) = (Fine!.Side, Width * Fine.Side);
        return use.At(CentreX(column % wide / side), CentreZ(column / wide / side));
    }

    /// <summary>The column of the level a place is in, under a point that lies in it.</summary>
    internal int ColumnOf(int place, in Vector3 point)
    {
        if (!IsFine(place)) return ColumnAt(point.X, point.Z);
        var (x, z) = SmallAt(point.X, point.Z);
        return z * Width * Fine!.Side + x;
    }

    /// <summary>The small column under a point on the map. The column comes from the same sums as everywhere, so that the two levels never disagree about an edge.</summary>
    private (int X, int Z) SmallAt(float x, float z)
    {
        var side = Fine!.Side;
        double ax = (x - (double)OriginX) / CellSize, az = (z - (double)OriginZ) / CellSize;
        int cx = (int)Math.Floor(ax), cz = (int)Math.Floor(az);
        return (cx * side + Math.Clamp((int)((ax - cx) * side), 0, side - 1), cz * side + Math.Clamp((int)((az - cz) * side), 0, side - 1));
    }

    /// <summary>The stretch in a small column a point lies in, or -1.</summary>
    private int LocateFine(in Vector3 point)
    {
        if (Fine == null) return -1;
        var (x, z) = SmallAt(point.X, point.Z);
        var (first, end) = Fine.At(Width, Depth, x, z);
        for (var i = first; i < end; i++)
            if (point.Y >= YLow + Fine.Low[i] * Step - Slack && point.Y <= YLow + Fine.High[i] * Step + Slack) return Low.Length + i;
        return -1;
    }

    /// <summary>
    /// The places beside a place where one of the two lies in a small column: for one of the map's own, the small columns in its column and
    /// along the edges of those beside it; for one in a small column, the four round it and the map's own places it can be left into.
    /// </summary>
    internal void FineSteps(int place, int column, List<FineStep> into)
    {
        into.Clear();
        if (Fine is not { } fine || IsWater(place)) return;
        var wide = Width * fine.Side;
        if (IsFine(place))
        {
            int x = column % wide, z = column / wide, i = place - Low.Length;
            Span<int> columns = stackalloc int[5];
            var n = AirFine.Columns(fine.Side, Width, Depth, x, z, columns);
            for (var k = 0; k < n; k++)
                for (var j = First[columns[k]]; j < First[columns[k] + 1]; j++)
                    if ((Info[j] & WaterBit) == 0) Join(Low[j], High[j], fine.Low[i], fine.High[i], j, columns[k]);
            Small(x - 1, z, fine.Low[i], fine.High[i]);
            Small(x + 1, z, fine.Low[i], fine.High[i]);
            Small(x, z - 1, fine.Low[i], fine.High[i]);
            Small(x, z + 1, fine.Low[i], fine.High[i]);
            return;
        }
        int side = fine.Side, cx = column % Width, cz = column / Width;
        if (fine.BlockOf[column] >= 0)
            for (var k = 0; k < side * side; k++) Small(cx * side + k % side, cz * side + k / side, Low[place], High[place]);
        if (cx > 0 && fine.BlockOf[column - 1] >= 0)
            for (var k = 0; k < side; k++) Small(cx * side - 1, cz * side + k, Low[place], High[place]);
        if (cx < Width - 1 && fine.BlockOf[column + 1] >= 0)
            for (var k = 0; k < side; k++) Small((cx + 1) * side, cz * side + k, Low[place], High[place]);
        if (cz > 0 && fine.BlockOf[column - Width] >= 0)
            for (var k = 0; k < side; k++) Small(cx * side + k, cz * side - 1, Low[place], High[place]);
        if (cz < Depth - 1 && fine.BlockOf[column + Width] >= 0)
            for (var k = 0; k < side; k++) Small(cx * side + k, (cz + 1) * side, Low[place], High[place]);

        void Small(int x, int z, ushort low, ushort high)
        {
            var (first, end) = fine.At(Width, Depth, x, z);
            for (var i = first; i < end; i++) Join(low, high, fine.Low[i], fine.High[i], Low.Length + i, z * wide + x);
        }
        void Join(ushort lowA, ushort highA, ushort lowB, ushort highB, int to, int at)
        {
            if (AirPlaces.Overlap(lowA, highA, lowB, highB, MinOverlap)) into.Add(new(to, at, YLow + Math.Max(lowA, lowB) * Step, YLow + Math.Min(highA, highB) * Step));
        }
    }

    /// <summary>
    /// <see cref="Headroom"/> along the piece of a line that lies over column <paramref name="cx"/>, <paramref name="cz"/>, small column by
    /// small column: every point of the piece must lie in a stretch of the one it is over.
    /// </summary>
    /// <param name="x0">Where the piece starts across the column, 0 to 1, and at what height; where it ends.</param>
    private float FineRoom(int cx, int cz, double x0, double z0, double y0, double x1, double z1, double y1)
    {
        if (Fine is not { } fine || fine.BlockOf[cz * Width + cx] is var block && block < 0) return -1;
        var side = fine.Side;
        (x0, z0, x1, z1) = (x0 * side, z0 * side, x1 * side, z1 * side);
        int x = Math.Clamp((int)Math.Floor(x0), 0, side - 1), z = Math.Clamp((int)Math.Floor(z0), 0, side - 1);
        int ex = Math.Clamp((int)Math.Floor(x1), 0, side - 1), ez = Math.Clamp((int)Math.Floor(z1), 0, side - 1);
        int nx = Math.Abs(ex - x), nz = Math.Abs(ez - z), sx = ex > x ? 1 : -1, sz = ez > z ? 1 : -1;
        double wx = nx > 0 ? 1 / Math.Abs(x1 - x0) : 0, wz = nz > 0 ? 1 / Math.Abs(z1 - z0) : 0;
        double tx = nx > 0 ? (sx > 0 ? x + 1 - x0 : x0 - x) * wx : double.PositiveInfinity, tz = nz > 0 ? (sz > 0 ? z + 1 - z0 : z0 - z) * wz : double.PositiveInfinity;
        double t = 0;
        var room = float.MaxValue;
        while (true)
        {
            var last = nx == 0 && nz == 0;
            var next = last ? 1 : Math.Clamp(Math.Min(tx, tz), t, 1);
            float from = (float)(y0 + (y1 - y0) * t), to = (float)(y0 + (y1 - y0) * next);
            float low = MathF.Min(from, to), high = MathF.Max(from, to), here = -1;
            var (first, end) = fine.Of(block, x, z);
            for (var i = first; i < end && here < 0; i++)
                if (low >= YLow + fine.Low[i] * Step - Slack && high <= YLow + fine.High[i] * Step + Slack) here = MathF.Max(0, YLow + fine.High[i] * Step - high);
            if (here < 0) return -1;
            room = MathF.Min(room, here);
            if (last) return room;
            // Through a corner either way round will do: the corner itself belongs to both small columns the line lies in.
            t = next;
            if (tx <= tz)
            {
                x += sx;
                tx = --nx > 0 ? tx + wx : double.PositiveInfinity;
            }
            else
            {
                z += sz;
                tz = --nz > 0 ? tz + wz : double.PositiveInfinity;
            }
        }
    }

    /// <summary>
    /// Joins the regions (numbers in <paramref name="region"/>, sizes in <paramref name="sizes"/>) that hang together through small columns: the
    /// larger number becomes the smaller one, and its size goes to it.
    /// </summary>
    private void JoinThroughFine(int[] region, List<int> sizes)
    {
        if (Fine == null || sizes.Count < 2) return;
        var root = new int[sizes.Count];
        for (var i = 0; i < root.Length; i++) root[i] = i;
        int Root(int r)
        {
            while (root[r] != r) r = root[r] = root[root[r]];
            return r;
        }
        FineTouches((a, b, _, _) =>
        {
            int from = Root(region[a]), to = Root(region[b]);
            if (from == to) return;
            var (keep, go) = (Math.Min(from, to), Math.Max(from, to));
            root[go] = keep;
            sizes[keep] += sizes[go];
            sizes[go] = 0;
        });
        for (var i = 0; i < region.Length; i++) region[i] = Root(region[i]);
    }

    /// <summary>Every touching of two places with different homes where at least one lies in a small column: the two homes, and the heights shared.</summary>
    private void FineTouches(Action<int, int, ushort, ushort> found)
    {
        var fine = Fine!;
        var wide = Width * fine.Side;
        Span<int> columns = stackalloc int[5];
        for (var column = 0; column < fine.BlockOf.Length; column++)
        {
            if (fine.BlockOf[column] is var block && block < 0) continue;
            for (var k = 0; k < fine.Side * fine.Side; k++)
            {
                int x = column % Width * fine.Side + k % fine.Side, z = column / Width * fine.Side + k / fine.Side;
                var (first, end) = fine.Of(block, k % fine.Side, k / fine.Side);
                if (first == end) continue;
                var n = AirFine.Columns(fine.Side, Width, Depth, x, z, columns);
                for (var i = first; i < end; i++)
                {
                    for (var c = 0; c < n; c++)
                        for (var j = First[columns[c]]; j < First[columns[c] + 1]; j++)
                            if ((Info[j] & WaterBit) == 0) Touch(i, j, Low[j], High[j]);
                    for (var s = 0; s < 2; s++)
                    {
                        var (other, stop) = fine.At(Width, Depth, x + (s == 0 ? 1 : 0), z + (s == 1 ? 1 : 0));
                        for (; other < stop; other++) Touch(i, fine.Home[other], fine.Low[other], fine.High[other]);
                    }
                }
            }
        }

        void Touch(int i, int home, ushort low, ushort high)
        {
            if (home != fine.Home[i] && AirPlaces.Overlap(low, high, fine.Low[i], fine.High[i], MinOverlap))
                found(fine.Home[i], home, Math.Max(low, fine.Low[i]), Math.Min(high, fine.High[i]));
        }
    }
}
