using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading;

namespace Provenance.Core.Logic.Nav.Air;

/// <summary>One stretch of free space in a column: the heights a path may have there.</summary>
/// <param name="Low">The lowest height a path may have (the floor or the water's top plus the margin).</param>
/// <param name="High">The highest (the ceiling or the water's top less the margin).</param>
/// <param name="Region">Which region it belongs to (see <see cref="AirMap.Regions"/>).</param>
/// <param name="OpenBelow">Nothing closes it from below: <paramref name="Low"/> is the map's own lower end.</param>
/// <param name="OpenAbove">Open sky: <paramref name="High"/> is the map's own upper end.</param>
public readonly record struct AirInterval(float Low, float High, AirMedium Medium, int Region, bool OpenBelow, bool OpenAbove);

/// <summary>Free space that hangs together: from any place in it every other can be reached.</summary>
/// <param name="Places">How many stretches of free space (column by column) it is made of.</param>
/// <param name="Group">Regions with the same number are joined through the top of water: one can be reached from the other when a path may both fly and dive.</param>
public readonly record struct AirRegion(int Places, AirMedium Medium, int Group);

/// <summary>
/// The flight map of a zone: for every column of a grid over the zone, the heights at which a flying (or diving)
/// character is free, already kept clear of everything solid by the map's margins. It is our own structure, made
/// so that the faults of a map of hollow shells can't happen: space under the ground is not free, every free place
/// keeps its distance from walls, and whether one place can be reached from another is known without a search.
/// Built once by <see cref="AirMapBuilder"/> (or read back by <see cref="Load"/>) and never changed after, so any
/// number of threads may ask it at the same time.
/// </summary>
public sealed partial class AirMap
{
    private const uint WaterBit = AirPlaces.WaterBit, OpenBelowBit = AirPlaces.OpenBelowBit, OpenAboveBit = AirPlaces.OpenAboveBit, PairAboveBit = AirPlaces.PairAboveBit;
    private const int FlagBits = 4;
    private const uint FlagMask = (1u << FlagBits) - 1;

    /// <summary>Heights along a line are worked out anew at every column; this much is forgiven when they are compared.</summary>
    internal const float Slack = 0.01f;
    /// <summary>A snapped point keeps this far from the edge of its column, so that rounding can't put it next door.</summary>
    private const float Inset = 0.02f;

    private const uint Magic = 0x4D415650; // "PVAM"
    /// <summary>
    /// What a saved map says it is: raised whenever <see cref="AirMapBuilder"/> builds differently from the same input or
    /// <see cref="Save"/> writes another form (up to 0.62.0 it told the form alone, 1).
    /// </summary>
    public const ushort Version = 9;

    internal readonly int Width, Depth;
    internal readonly float OriginX, OriginZ, CellSize;
    internal readonly float YLow, Step;
    /// <summary>The stored height of the map's upper end.</summary>
    internal readonly ushort Top;
    /// <summary>Per column where its stretches start in the arrays below; one more entry closes the last column.</summary>
    internal readonly int[] First;
    internal readonly ushort[] Low, High;
    /// <summary>Per stretch: its region, and in the lowest bits what it is.</summary>
    internal readonly uint[] Info;

    /// <summary>
    /// The map in the rough, for the search to plan with before it steps from place to place: the grid is cut into
    /// blocks of <see cref="Block"/> columns a side, and the places of a block that hang together inside it without
    /// a step in their floors are one part. Per place its part; per part where its middle lies, whether it is water,
    /// and the parts it touches.
    /// </summary>
    internal int[] PartOf = Array.Empty<int>();
    internal Vector3[] PartAt = Array.Empty<Vector3>();
    internal bool[] PartWater = Array.Empty<bool>();
    internal int[] PartFirst = Array.Empty<int>(), PartBeside = Array.Empty<int>();
    /// <summary>Per pair of touching parts the heights between which one passes from the one into the other.</summary>
    internal float[] PartPassLow = Array.Empty<float>(), PartPassHigh = Array.Empty<float>();
    internal const int Block = 16;
    /// <summary>Places whose lowest heights differ by more than this from one column to the next are not one part, in yalms.</summary>
    private const float PartStep = 8f;
    /// <summary>The highest bit of a part's number in <see cref="PartBeside"/>: the two touch only through small columns.</summary>
    internal const uint FineEdge = 0x80000000;
    private volatile bool partsMade;
    private readonly object partsLock = new();

    private readonly AirRegion[] regions;
    private readonly ConcurrentBag<AirSearch> searches = new();

    internal AirMap(AirSettings settings, float originX, float originZ, int width, int depth, float yLow, float step, ushort top,
        int[] first, ushort[] low, ushort[] high, byte[] flags, AirFine? fine = null)
    {
        Settings = settings;
        OriginX = originX;
        OriginZ = originZ;
        Width = width;
        Depth = depth;
        CellSize = settings.Cell;
        YLow = yLow;
        Step = step;
        Top = top;
        First = first;
        Low = low;
        High = high;
        Info = new uint[low.Length];
        MinOverlap = AirPlaces.JoinSteps(settings, step);
        if (fine is { Home.Length: 0 }) fine.Hang(new(originX, originZ, width, depth, first, low, high, flags), MinOverlap, int.MaxValue);
        Fine = fine;
        regions = Link(flags);
    }

    /// <summary>
    /// The least overlap, in height steps, by which stretches of neighbouring columns must overlap to join: the free
    /// space between their floors and ceilings must overlap by <see cref="AirSettings.MinGap"/>, and the stretches
    /// already have the margins taken off both ends (0 with the default settings, where the minimum gap is just the
    /// two margins). The one rule for regions, for what <see cref="Keep"/> keeps, for the rough plan and for the
    /// search's steps from column to column.
    /// </summary>
    internal readonly int MinOverlap;

    /// <summary>Where a column's stretches start in the map's arrays, and where they end (exclusive).</summary>
    internal int FirstOf(int column) => First[column];
    internal int EndOf(int column) => First[column + 1];

    /// <summary>
    /// Whether two stretches of neighbouring columns join (one kind, overlapping by <see cref="MinOverlap"/>), and the
    /// heights they share.
    /// </summary>
    internal bool Share(int a, int b, out float low, out float high)
    {
        low = high = 0;
        if (((Info[a] ^ Info[b]) & WaterBit) != 0 || !AirPlaces.Overlap(Low[a], High[a], Low[b], High[b], MinOverlap)) return false;
        low = YLow + Math.Max(Low[a], Low[b]) * Step;
        high = YLow + Math.Min(High[a], High[b]) * Step;
        return true;
    }

    /// <summary>
    /// Whether a step diagonally from column (cx, cz) to (nx, nz) at height <paramref name="y"/> is free: across a
    /// corner of the grid only when the two columns it brushes are free there as well.
    /// </summary>
    internal bool CornerFree(int cx, int cz, int nx, int nz, float y, bool water)
        => Covers(cz * Width + nx, y, y, water) && Covers(nz * Width + cx, y, y, water);

    /// <summary>
    /// The stretch on the other side of the water's top from <paramref name="place"/> in its column (the air above
    /// water, or the water below air), or -1 where there is none.
    /// </summary>
    internal int Through(int place, int column)
    {
        var first = place == First[column];
        return AirPlaces.Through(Info[place], first ? 0u : Info[place - 1], place, first);
    }

    public AirSettings Settings { get; }
    /// <summary>Columns along X and along Z.</summary>
    public (int X, int Z) Size => (Width, Depth);
    /// <summary>The corner of the grid with the lowest X and Z.</summary>
    public Vector2 Origin => new(OriginX, OriginZ);
    /// <summary>Everything the map covers; nothing outside it is free.</summary>
    public Box3 Bounds => new(new Vector3(OriginX, YLow, OriginZ), new Vector3(OriginX + Width * CellSize, YLow + Top * Step, OriginZ + Depth * CellSize));
    public int ColumnCount => Width * Depth;
    /// <summary>How many stretches of free space all columns have together.</summary>
    public int PlaceCount => Low.Length;
    /// <summary>The regions, the largest first.</summary>
    public IReadOnlyList<AirRegion> Regions => regions;
    /// <summary>What the map holds in memory, in bytes.</summary>
    public long MemoryBytes => First.Length * 4L + Low.Length * 12L + regions.Length * 12L + PartAt.Length * 21L + PartBeside.Length * 13L + 256 + (Fine?.Bytes ?? 0);
    /// <summary>How many parts the search's rough plan of the map has.</summary>
    public int PartCount => PartAt.Length;

    internal float LowOf(int place) => YLow + (IsFine(place) ? Fine!.Low[place - Low.Length] : Low[place]) * Step;
    internal float HighOf(int place) => YLow + (IsFine(place) ? Fine!.High[place - Low.Length] : High[place]) * Step;
    internal bool IsWater(int place) => !IsFine(place) && (Info[place] & WaterBit) != 0;
    internal int RegionOf(int place) => (int)(Info[HomeOf(place)] >> FlagBits);
    internal float CentreX(int cx) => OriginX + (cx + 0.5f) * CellSize;
    internal float CentreZ(int cz) => OriginZ + (cz + 0.5f) * CellSize;

    /// <summary>The stretches of free space of the column <paramref name="x"/>, <paramref name="z"/>, from the lowest up.</summary>
    public void Column(int x, int z, List<AirInterval> into)
    {
        into.Clear();
        if ((uint)x >= (uint)Width || (uint)z >= (uint)Depth) return;
        var column = z * Width + x;
        for (var i = First[column]; i < First[column + 1]; i++)
            into.Add(new AirInterval(LowOf(i), HighOf(i), IsWater(i) ? AirMedium.Water : AirMedium.Air, RegionOf(i), (Info[i] & OpenBelowBit) != 0, (Info[i] & OpenAboveBit) != 0));
    }

    /// <summary>The column a point lies in, or -1 when it is off the map.</summary>
    internal int ColumnAt(float x, float z)
    {
        // The same sums as the walk along a line (Sight) makes, so that the two never disagree about a point on an edge.
        var cx = (int)Math.Floor((x - (double)OriginX) / CellSize);
        var cz = (int)Math.Floor((z - (double)OriginZ) / CellSize);
        return (uint)cx < (uint)Width && (uint)cz < (uint)Depth ? cz * Width + cx : -1;
    }

    /// <summary>The stretch of free space a point lies in, or -1 when it is not free for this way of moving.</summary>
    internal int Locate(in Vector3 point, AirMode mode)
    {
        var column = ColumnAt(point.X, point.Z);
        if (column < 0) return -1;
        for (var i = First[column]; i < First[column + 1]; i++)
        {
            if (mode != AirMode.Either && IsWater(i) != (mode == AirMode.Dive)) continue;
            if (point.Y >= LowOf(i) - Slack && point.Y <= HighOf(i) + Slack) return i;
        }
        return mode == AirMode.Dive ? -1 : LocateFine(point);
    }

    /// <summary>The region a point lies in, or -1 when it is not in free space.</summary>
    public int RegionAt(Vector3 point)
    {
        var place = Locate(point, AirMode.Either);
        return place < 0 ? -1 : RegionOf(place);
    }

    /// <summary>
    /// The height of what the free space a point lies in stands on (solid, or the top of water for air): straight down
    /// from the point nothing is in the way until just over it. Null when the point isn't in free space or nothing
    /// closes its free space from below.
    /// </summary>
    public float? FloorUnder(Vector3 point) => FloorOf(Locate(point, AirMode.Either));

    /// <summary>
    /// <see cref="FloorUnder"/> as near as the map knows it: from the small column over the point where there is one. A column's floor is the
    /// highest thing in it and those round it, so it may lie a few yalms to the side; a small column's at most about a yalm and a half.
    /// </summary>
    public float? SolidUnder(Vector3 point) => LocateFine(point) is >= 0 and var small ? FloorOf(small) : FloorUnder(point);

    private float? FloorOf(int place)
    {
        if (place < 0 || (IsFine(place) ? Fine!.Low[place - Low.Length] == 0 : (Info[place] & OpenBelowBit) != 0)) return null;
        return LowOf(place) - (IsFine(place) ? Settings.FineMargin : Settings.Margin);
    }

    /// <summary>The waterline of a paired air and water column, between its two clearance margins.</summary>
    internal Vector3? DiveSurface(Vector3 free)
    {
        var here = Locate(free, AirMode.Either);
        if (here < 0) return null;
        if (IsFine(here)) return Fine!.OverDivable[here - Low.Length] ? free with { Y = LowOf(here) - Settings.FineMargin } : null;
        var other = Through(here, ColumnAt(free.X, free.Z));
        if (other < 0) return null;
        var y = (HighOf(Math.Min(here, other)) + LowOf(Math.Max(here, other))) / 2;
        return new Vector3(free.X, y, free.Z);
    }

    /// <summary>Whether a path that moves this way can lead from one region to the other.</summary>
    public bool Joined(int regionA, int regionB, AirMode mode)
    {
        if ((uint)regionA >= (uint)regions.Length || (uint)regionB >= (uint)regions.Length) return false;
        if (mode == AirMode.Either) return regions[regionA].Group == regions[regionB].Group;
        var medium = mode == AirMode.Dive ? AirMedium.Water : AirMedium.Air;
        return regionA == regionB && regions[regionA].Medium == medium;
    }

    /// <summary>Whether the column is free of this kind from <paramref name="from"/> up to <paramref name="to"/> in one stretch.</summary>
    internal bool Covers(int column, float from, float to, bool water) => Headroom(column, from, to, water) >= 0;

    /// <summary>
    /// How far above <paramref name="to"/> the column's stretch that holds <paramref name="from"/> to <paramref name="to"/> (of
    /// this kind) reaches (its ceiling less the map's margin), at least 0; -1 when no one stretch holds it.
    /// </summary>
    private float Headroom(int column, float from, float to, bool water)
    {
        for (var i = First[column]; i < First[column + 1]; i++)
        {
            var high = YLow + High[i] * Step;
            if (to > high + Slack) continue;
            return from >= YLow + Low[i] * Step - Slack && ((Info[i] & WaterBit) != 0) == water ? MathF.Max(0, high - to) : -1;
        }
        return -1;
    }

    /// <summary>
    /// Whether the straight line between two free points is free all the way and stays in air (or in water): it is
    /// then also clear of everything solid by the map's margins, or by half a body to the side where a small column makes it free
    /// (<see cref="AirSettings.HalfWidth"/>). False when either end is not in free space.
    /// </summary>
    public bool Clear(Vector3 a, Vector3 b)
    {
        int from = Locate(a, AirMode.Either), to = Locate(b, AirMode.Either);
        return from >= 0 && to >= 0 && IsWater(from) == IsWater(to) && Sight(a, b, IsWater(from), FineUse.All);
    }

    /// <summary>
    /// How far the straight line between two free points could be lifted and still lie in the same free stretches all the
    /// way (in air or in water alike): the least, over the columns under it, of how far its stretch there reaches above the
    /// line's highest point over it, the map's margin below any ceiling already kept. The map's own top counts as a ceiling
    /// in open sky. Null when the line isn't free (<see cref="Clear"/>).
    /// </summary>
    public float? FreeAbove(Vector3 a, Vector3 b)
    {
        int from = Locate(a, AirMode.Either), to = Locate(b, AirMode.Either);
        if (from < 0 || to < 0 || IsWater(from) != IsWater(to)) return null;
        return Along(a, b, IsWater(from), FineUse.All, out var room) ? room : null;
    }

    /// <summary>
    /// Walks the columns under the line from <paramref name="from"/> to <paramref name="to"/> and asks of each that the
    /// part of the line over it lies in one free stretch. Because the heights of a line run on without a jump from
    /// one column into the next, the stretches it passes through are joined to each other.
    /// </summary>
    /// <param name="use">Where a small column's word counts too, for a line in air.</param>
    internal bool Sight(in Vector3 from, in Vector3 to, bool water, in FineUse use) => Along(from, to, water, use, out _);

    /// <summary><see cref="Sight"/>, also telling the least room above the line (<see cref="FreeAbove"/>).</summary>
    private bool Along(in Vector3 from, in Vector3 to, bool water, in FineUse use, out float room)
    {
        room = float.MaxValue;
        // Always walked the same way round, so that a line is free or not whichever end is named first.
        var swap = to.X != from.X ? to.X < from.X : to.Z != from.Z ? to.Z < from.Z : to.Y < from.Y;
        Vector3 a = swap ? to : from, b = swap ? from : to;
        double side = CellSize;
        double ax = (a.X - (double)OriginX) / side, az = (a.Z - (double)OriginZ) / side;
        double bx = (b.X - (double)OriginX) / side, bz = (b.Z - (double)OriginZ) / side;
        int cx = (int)Math.Floor(ax), cz = (int)Math.Floor(az), ex = (int)Math.Floor(bx), ez = (int)Math.Floor(bz);
        if ((uint)cx >= (uint)Width || (uint)cz >= (uint)Depth || (uint)ex >= (uint)Width || (uint)ez >= (uint)Depth) return false;

        int nx = Math.Abs(ex - cx), nz = Math.Abs(ez - cz);
        int sx = ex > cx ? 1 : -1, sz = ez > cz ? 1 : -1;
        // How far along the line (0 at a, 1 at b) one column is wide, and where the line leaves the column it starts in.
        double wx = nx > 0 ? 1.0 / Math.Abs(bx - ax) : 0, wz = nz > 0 ? 1.0 / Math.Abs(bz - az) : 0;
        double tx = nx > 0 ? (sx > 0 ? cx + 1 - ax : ax - cx) * wx : double.PositiveInfinity;
        double tz = nz > 0 ? (sz > 0 ? cz + 1 - az : az - cz) * wz : double.PositiveInfinity;
        double dy = b.Y - (double)a.Y, t = 0;
        while (true)
        {
            var last = nx == 0 && nz == 0;
            var next = last ? 1 : Math.Min(1, Math.Min(tx, tz));
            float y0 = (float)(a.Y + dy * t), y1 = (float)(a.Y + dy * next);
            var here = Headroom(cz * Width + cx, MathF.Min(y0, y1), MathF.Max(y0, y1), water);
            if (here < 0 && (water || !use.At(CentreX(cx), CentreZ(cz))
                || (here = FineRoom(cx, cz, ax + (bx - ax) * t - cx, az + (bz - az) * t - cz, y0, ax + (bx - ax) * next - cx, az + (bz - az) * next - cz, y1)) < 0)) return false;
            room = MathF.Min(room, here);
            if (last) return true;
            // The same corner can be one X step but several Z steps away. Adding those steps
            // rounds differently. Within 1e-10 of the line's length, check all four columns
            // conservatively, including near misses.
            const double tie = 1e-10;
            if (tx + tie < tz)
            {
                cx += sx;
                t = tx;
                tx = --nx > 0 ? tx + wx : double.PositiveInfinity;
            }
            else if (tz + tie < tx)
            {
                cz += sz;
                t = tz;
                tz = --nz > 0 ? tz + wz : double.PositiveInfinity;
            }
            else
            {
                // Straight through the corner where four columns meet: the two it only touches must be free there too.
                double cornerX = sx > 0 ? 1 : 0, cornerZ = sz > 0 ? 1 : 0;
                float besideX = Headroom(cz * Width + cx + sx, y1, y1, water), besideZ = Headroom((cz + sz) * Width + cx, y1, y1, water);
                if (besideX < 0 && !water && use.At(CentreX(cx + sx), CentreZ(cz))) besideX = FineRoom(cx + sx, cz, 1 - cornerX, cornerZ, y1, 1 - cornerX, cornerZ, y1);
                if (besideZ < 0 && !water && use.At(CentreX(cx), CentreZ(cz + sz))) besideZ = FineRoom(cx, cz + sz, cornerX, 1 - cornerZ, y1, cornerX, 1 - cornerZ, y1);
                var beside = MathF.Min(besideX, besideZ);
                if (beside < 0) return false;
                room = MathF.Min(room, beside);
                cx += sx;
                cz += sz;
                t = tx;
                tx = --nx > 0 ? tx + wx : double.PositiveInfinity;
                tz = --nz > 0 ? tz + wz : double.PositiveInfinity;
            }
            if (t > 1) t = 1;
        }
    }

    /// <summary>
    /// The nearest free position to a point, for this way of moving: lifts a spot on the ground into the air above
    /// it. Pockets (regions smaller than <see cref="AirSettings.SnapRegion"/>) are passed over. False when nothing
    /// free lies within <see cref="AirSettings.SnapReach"/>.
    /// </summary>
    public bool Snap(Vector3 point, AirMode mode, out Vector3 free)
    {
        // A character already in mapped water is evidence that this place is usable, even if its water
        // region is small. The guessing rule still applies when the point isn't already inside that medium.
        if (mode == AirMode.Dive && Locate(point, AirMode.Dive) >= 0)
        {
            free = point;
            return true;
        }
        return Snap(point, mode, -1, -1, out free);
    }

    /// <summary>
    /// The nearest free position to a point that a path moving this way can reach from <paramref name="reachableFrom"/>
    /// (which must itself be free). False when there is none within <see cref="AirSettings.SnapReach"/>.
    /// </summary>
    public bool Snap(Vector3 point, AirMode mode, Vector3 reachableFrom, out Vector3 free)
    {
        free = default;
        var from = Locate(reachableFrom, mode);
        if (from < 0) return false;
        var region = RegionOf(from);
        return mode == AirMode.Either ? Snap(point, mode, -1, regions[region].Group, out free) : Snap(point, mode, region, -1, out free);
    }

    private bool Snap(Vector3 point, AirMode mode, int onlyRegion, int onlyGroup, out Vector3 free)
    {
        free = default;
        var reach = Settings.SnapReach;
        var best = reach * reach;
        var found = false;
        // The same sums as ColumnAt, so that a point on a column's edge is taken to lie in the same column.
        var px = (int)Math.Floor((point.X - (double)OriginX) / CellSize);
        var pz = (int)Math.Floor((point.Z - (double)OriginZ) / CellSize);
        var rings = (int)MathF.Ceiling(reach / CellSize);
        for (var ring = 0; ring <= rings; ring++)
        {
            // Every column of this ring is at least ring - 1 cells away.
            var nearest = (ring - 1) * CellSize;
            if (ring > 1 && nearest * nearest >= best) break;
            for (var dz = -ring; dz <= ring; dz++)
            {
                var cz = pz + dz;
                if ((uint)cz >= (uint)Depth) continue;
                var edge = dz == -ring || dz == ring;
                for (var dx = -ring; dx <= ring; dx += edge || ring == 0 ? 1 : 2 * ring)
                {
                    var cx = px + dx;
                    if ((uint)cx >= (uint)Width) continue;
                    var x = Math.Clamp(point.X, OriginX + cx * CellSize + Inset, OriginX + (cx + 1) * CellSize - Inset);
                    var z = Math.Clamp(point.Z, OriginZ + cz * CellSize + Inset, OriginZ + (cz + 1) * CellSize - Inset);
                    var flat = (x - point.X) * (x - point.X) + (z - point.Z) * (z - point.Z);
                    if (flat >= best) continue;
                    var column = cz * Width + cx;
                    for (var i = First[column]; i < First[column + 1]; i++)
                    {
                        if (mode != AirMode.Either && IsWater(i) != (mode == AirMode.Dive)) continue;
                        var region = RegionOf(i);
                        if (onlyRegion >= 0 ? region != onlyRegion
                            : onlyGroup >= 0 ? regions[region].Group != onlyGroup
                            : regions[region].Places < Settings.SnapRegion) continue;
                        var y = Math.Clamp(point.Y, LowOf(i), HighOf(i));
                        var distance = flat + (y - point.Y) * (y - point.Y);
                        if (distance >= best) continue;
                        best = distance;
                        free = new Vector3(x, y, z);
                        found = true;
                    }
                    if (mode == AirMode.Dive || Fine is not { } fine || fine.BlockOf[column] < 0) continue;
                    for (var k = 0; k < fine.Side * fine.Side; k++)
                    {
                        int smallX = cx * fine.Side + k % fine.Side, smallZ = cz * fine.Side + k / fine.Side;
                        var small = CellSize / fine.Side;
                        x = Math.Clamp(point.X, OriginX + smallX * small + Inset, OriginX + (smallX + 1) * small - Inset);
                        z = Math.Clamp(point.Z, OriginZ + smallZ * small + Inset, OriginZ + (smallZ + 1) * small - Inset);
                        flat = (x - point.X) * (x - point.X) + (z - point.Z) * (z - point.Z);
                        // Only right beside the point: a small column a few steps off may be free on the far side of a wall or a door.
                        if (flat >= best || flat > small * small) continue;
                        var (from, end) = fine.At(Width, Depth, smallX, smallZ);
                        for (var i = Low.Length + from; i < Low.Length + end; i++)
                        {
                            var region = RegionOf(i);
                            if (onlyRegion >= 0 ? region != onlyRegion
                                : onlyGroup >= 0 ? regions[region].Group != onlyGroup
                                : regions[region].Places < Settings.SnapRegion) continue;
                            var y = Math.Clamp(point.Y, LowOf(i), HighOf(i));
                            // Further down than the map keeps from a ceiling there is a floor between, further up perhaps a roof.
                            if (y < point.Y - Settings.Margin - Slack || y > point.Y + FineRise) continue;
                            var distance = flat + (y - point.Y) * (y - point.Y);
                            if (distance >= best) continue;
                            best = distance;
                            free = new Vector3(x, y, z);
                            found = true;
                        }
                    }
                }
            }
        }
        return found;
    }

    /// <summary>
    /// A path from one free point to another. The same request always gives the same path. Where there is none the
    /// answer says so and why; it is never a path that stops short.
    /// </summary>
    /// <param name="cancel">A search no longer wanted stops early, with no path (an extra search whose time ran out).</param>
    public AirPath Find(Vector3 from, Vector3 to, AirMode mode = AirMode.Fly, CancellationToken cancel = default)
    {
        Prepare();
        if (!searches.TryTake(out var search)) search = new AirSearch(this);
        try
        {
            return search.Find(from, to, mode, cancel);
        }
        finally
        {
            searches.Add(search);
        }
    }

    /// <summary>
    /// The same map with only the free space that can be reached, flying or diving, from near one of the points
    /// (each is snapped as <see cref="Snap(Vector3, AirMode, out Vector3)"/> does); the grid shrinks to what is left.
    /// A zone's collision goes on beyond where anyone can be: the sky over the lid that closes many zones, the
    /// space outside their walls, hollows inside rocks. A map of all of it is several times the size and of no
    /// use, so whoever builds a map names the places that matter (where the player stands, the zone's aetherytes,
    /// the places to be flown to) and keeps what belongs to them. Whatever is dropped counts as not free. The map
    /// itself is returned when none of the points has free space near it. <see cref="AirMapBuilder"/> does the
    /// same while it builds, which is quicker than building everything first.
    /// </summary>
    public AirMap Keep(IEnumerable<Vector3> near)
    {
        // The builder's own rule (one rule, so that a map cut down equals one built for the same points).
        var flags = new byte[Low.Length];
        for (var i = 0; i < flags.Length; i++) flags[i] = (byte)(Info[i] & FlagMask);
        var all = new AirPlaces.Places(OriginX, OriginZ, Width, Depth, First, Low, High, flags);
        var kept = AirPlaces.Keep(all, near as IReadOnlyList<Vector3> ?? new List<Vector3>(near), Settings, YLow, Step);
        return ReferenceEquals(kept, all) ? this
            : new AirMap(Settings, kept.MinX, kept.MinZ, kept.Width, kept.Depth, YLow, Step, Top, kept.First, kept.Low, kept.High, kept.Flags,
                Fine?.Within(kept, (int)MathF.Round((kept.MinX - OriginX) / CellSize), (int)MathF.Round((kept.MinZ - OriginZ) / CellSize), Width, MinOverlap,
                    (int)MathF.Ceiling(Settings.FineReach / Settings.Fine)));
    }

    /// <summary>
    /// Gives every stretch of free space its region: stretches of neighbouring columns belong together when they are
    /// of one kind and overlap by <see cref="MinOverlap"/>. Regions are numbered by size, the largest first. Regions of air and of water
    /// that meet at a water's top get the same group.
    /// </summary>
    private AirRegion[] Link(byte[] flags)
    {
        var count = Low.Length;
        var region = new int[count];
        Array.Fill(region, -1);
        var sizes = new List<int>();
        var stack = new Stack<(int Place, int Column)>();
        Span<int> beside = stackalloc int[4];
        for (var column = 0; column < First.Length - 1; column++)
            for (var seed = First[column]; seed < First[column + 1]; seed++)
            {
                if (region[seed] >= 0) continue;
                var id = sizes.Count;
                var size = 0;
                region[seed] = id;
                stack.Push((seed, column));
                while (stack.Count > 0)
                {
                    var (place, at) = stack.Pop();
                    size++;
                    AirPlaces.Beside(at, Width, Depth, beside);
                    foreach (var next in beside)
                    {
                        if (next < 0) continue;
                        for (var i = First[next]; i < First[next + 1]; i++)
                        {
                            if (region[i] >= 0 || ((flags[i] ^ flags[place]) & WaterBit) != 0) continue;
                            if (!AirPlaces.Overlap(Low[i], High[i], Low[place], High[place], MinOverlap)) continue;
                            region[i] = id;
                            stack.Push((i, next));
                        }
                    }
                }
                sizes.Add(size);
            }

        for (var i = 0; i < count; i++) Info[i] = flags[i] & FlagMask;
        JoinThroughFine(region, sizes);
        var order = new List<int>();
        for (var i = 0; i < sizes.Count; i++)
            if (sizes[i] > 0) order.Add(i);
        order.Sort((a, b) => sizes[a] != sizes[b] ? sizes[b].CompareTo(sizes[a]) : a.CompareTo(b));
        var renumbered = new int[sizes.Count];
        for (var i = 0; i < order.Count; i++) renumbered[order[i]] = i;

        var group = new int[order.Count];
        for (var i = 0; i < group.Length; i++) group[i] = i;
        int Root(int r)
        {
            while (group[r] != r) r = group[r] = group[group[r]];
            return r;
        }
        var media = new AirMedium[order.Count];
        for (var i = 0; i < count; i++)
        {
            var id = renumbered[region[i]];
            Info[i] = (uint)id << FlagBits | flags[i] & FlagMask;
            media[id] = (flags[i] & WaterBit) != 0 ? AirMedium.Water : AirMedium.Air;
        }
        for (var i = 0; i < count - 1; i++)
        {
            if (AirPlaces.Through(flags[i], 0u, i, true) != i + 1) continue; // each pair once, from the water below
            int a = Root(RegionOf(i)), b = Root(RegionOf(i + 1));
            if (a != b) group[Math.Max(a, b)] = Math.Min(a, b); // the lower number names the group
        }
        var result = new AirRegion[order.Count];
        for (var i = 0; i < result.Length; i++) result[i] = new AirRegion(sizes[order[i]], media[i], Root(i));
        return result;
    }

    /// <summary>
    /// Makes what the search plans with (the map in the rough) now rather than at the first request. A map that is
    /// only asked what is free, or only cut down with <see cref="Keep"/>, never needs it.
    /// </summary>
    public void Prepare()
    {
        if (partsMade) return;
        lock (partsLock)
        {
            if (partsMade) return;
            Parts();
            partsMade = true;
        }
    }

    /// <summary>
    /// Makes the rough plan (see <see cref="PartOf"/>): floods every block for the places that hang together inside
    /// it, then notes which parts touch across the blocks' edges or through the top of water.
    /// </summary>
    private void Parts()
    {
        var count = Low.Length;
        var partOf = new int[count];
        Array.Fill(partOf, -1);
        PartOf = partOf;
        var middles = new List<Vector3>();
        var water = new List<bool>();
        var stack = new Stack<(int Place, int Column)>();
        var step = (int)(PartStep / Step);
        Span<int> beside = stackalloc int[4];
        for (var column = 0; column < First.Length - 1; column++)
            for (var seed = First[column]; seed < First[column + 1]; seed++)
            {
                if (PartOf[seed] >= 0) continue;
                var id = middles.Count;
                int blockX = column % Width / Block, blockZ = column / Width / Block;
                double sumX = 0, sumY = 0, sumZ = 0;
                var size = 0;
                PartOf[seed] = id;
                stack.Push((seed, column));
                while (stack.Count > 0)
                {
                    var (place, at) = stack.Pop();
                    int x = at % Width, z = at / Width;
                    size++;
                    sumX += CentreX(x);
                    sumY += LowOf(place);
                    sumZ += CentreZ(z);
                    beside[0] = x > 0 && (x - 1) / Block == blockX ? at - 1 : -1;
                    beside[1] = x < Width - 1 && (x + 1) / Block == blockX ? at + 1 : -1;
                    beside[2] = z > 0 && (z - 1) / Block == blockZ ? at - Width : -1;
                    beside[3] = z < Depth - 1 && (z + 1) / Block == blockZ ? at + Width : -1;
                    foreach (var next in beside)
                    {
                        if (next < 0) continue;
                        for (var i = First[next]; i < First[next + 1]; i++)
                        {
                            if (PartOf[i] >= 0 || ((Info[i] ^ Info[place]) & WaterBit) != 0) continue;
                            if (!AirPlaces.Overlap(Low[i], High[i], Low[place], High[place], MinOverlap)) continue;
                            // The top of a wall and the ground at its foot hang together, but not as one part:
                            // the plan must see that between them lies a climb.
                            if (Math.Abs(Low[i] - Low[place]) > step) continue;
                            PartOf[i] = id;
                            stack.Push((i, next));
                        }
                    }
                }
                middles.Add(new Vector3((float)(sumX / size), (float)(sumY / size), (float)(sumZ / size)));
                water.Add(IsWater(seed));
            }
        PartAt = middles.ToArray();
        PartWater = water.ToArray();

        // Every pair of parts that touch, once each way, with the heights at which they touch.
        var pairs = new List<(long Pair, ushort Low, ushort High)>();
        void Touch(int a, int b, ushort low, ushort high)
        {
            if (a == b) return;
            pairs.Add(((long)a << 32 | (uint)b, low, high));
            pairs.Add(((long)b << 32 | (uint)a, low, high));
        }
        for (var column = 0; column < First.Length - 1; column++)
        {
            int x = column % Width, z = column / Width;
            for (var place = First[column]; place < First[column + 1]; place++)
            {
                if (AirPlaces.Through(Info[place], 0u, place, true) == place + 1) Touch(PartOf[place], PartOf[place + 1], High[place], Low[place + 1]);
                for (var side = 0; side < 2; side++)
                {
                    if (side == 0 ? x == Width - 1 : z == Depth - 1) continue;
                    var next = side == 0 ? column + 1 : column + Width;
                    for (var i = First[next]; i < First[next + 1]; i++)
                    {
                        if (PartOf[i] == PartOf[place] || ((Info[i] ^ Info[place]) & WaterBit) != 0) continue;
                        if (!AirPlaces.Overlap(Low[i], High[i], Low[place], High[place], MinOverlap)) continue;
                        Touch(PartOf[place], PartOf[i], Math.Max(Low[i], Low[place]), Math.Min(High[i], High[place]));
                    }
                }
            }
        }
        // Through small columns alone two parts touch only for a search that may use them.
        if (Fine != null)
        {
            var through = new Dictionary<(int, int), (ushort Low, ushort High)>();
            FineTouches((a, b, low, high) =>
            {
                (a, b) = (PartOf[a], PartOf[b]);
                if (a == b) return;
                if (a > b) (a, b) = (b, a);
                if (through.TryGetValue((a, b), out var known)) (low, high) = (Math.Min(low, known.Low), Math.Max(high, known.High));
                through[(a, b)] = (low, high);
            });
            foreach (var ((a, b), (low, high)) in through)
            {
                pairs.Add(((long)a << 32 | (uint)b | FineEdge, low, high));
                pairs.Add(((long)b << 32 | (uint)a | FineEdge, low, high));
            }
        }
        pairs.Sort();
        PartFirst = new int[PartAt.Length + 1];
        var edges = new List<int>();
        var passLow = new List<float>();
        var passHigh = new List<float>();
        long before = -1;
        foreach (var (pair, low, high) in pairs)
        {
            if (pair == before)
            {
                // The same two parts touching at another spot: the heights of all their touching together.
                passLow[^1] = MathF.Min(passLow[^1], YLow + low * Step);
                passHigh[^1] = MathF.Max(passHigh[^1], YLow + high * Step);
                continue;
            }
            before = pair;
            PartFirst[(int)(pair >> 32) + 1]++;
            edges.Add((int)(uint)pair);
            passLow.Add(YLow + low * Step);
            passHigh.Add(YLow + high * Step);
        }
        for (var i = 0; i < PartAt.Length; i++) PartFirst[i + 1] += PartFirst[i];
        PartBeside = edges.ToArray();
        PartPassLow = passLow.ToArray();
        PartPassHigh = passHigh.ToArray();
    }

    /// <summary>
    /// Writes the map in a compact form: per column how many stretches and what they are, their heights as the
    /// difference to the column before (most are small). Regions are not written; they follow from the rest.
    /// </summary>
    public void Save(Stream stream)
    {
        using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(Magic);
        w.Write(Version);
        w.Write(Settings.Cell);
        w.Write(Settings.Widen);
        w.Write(Settings.Margin);
        w.Write(Settings.MinGap);
        w.Write(Settings.Headroom);
        w.Write(Settings.HeightStep);
        w.Write(Settings.Fine);
        w.Write(Settings.HalfWidth);
        w.Write(Settings.FineMargin);
        w.Write(Settings.FineGap);
        w.Write(Settings.FineGain);
        w.Write(Settings.FineReach);
        w.Write(Settings.SearchLimit);
        w.Write(Settings.SnapReach);
        w.Write(Settings.SnapRegion);
        w.Write(OriginX);
        w.Write(OriginZ);
        w.Write(Width);
        w.Write(Depth);
        w.Write(YLow);
        w.Write(Step);
        w.Write(Top);
        w.Write(Low.Length);

        var buffer = new byte[1 << 16];
        var used = 0;
        void Number(int value)
        {
            var bits = (uint)(value << 1 ^ value >> 31); // small numbers of either sign become small unsigned ones
            while (bits >= 0x80)
            {
                buffer[used++] = (byte)(bits | 0x80);
                bits >>= 7;
            }
            buffer[used++] = (byte)bits;
        }
        var before = 0;
        var beforeCount = 0;
        for (var column = 0; column < First.Length - 1; column++)
        {
            if (used > buffer.Length - 4096)
            {
                w.Write(buffer, 0, used);
                used = 0;
            }
            int first = First[column], n = First[column + 1] - first;
            var firstFlags = n > 0 ? Info[first] & FlagMask : 0u;
            buffer[used++] = (byte)((uint)Math.Min(n, 7) | firstFlags << 3);
            if (n >= 7) Number(n);
            for (var k = 0; k < n; k++)
            {
                var i = first + k;
                var flags = Info[i] & FlagMask;
                if (k > 0) buffer[used++] = (byte)flags;
                var known = k < beforeCount;
                if ((flags & OpenBelowBit) == 0) Number(Low[i] - (known ? Low[before + k] : 0));
                if ((flags & OpenAboveBit) == 0) Number(High[i] - (known ? High[before + k] : 0));
                if (used > buffer.Length - 64)
                {
                    w.Write(buffer, 0, used);
                    used = 0;
                }
            }
            before = first;
            beforeCount = n;
        }
        w.Write(buffer, 0, used);
        w.Write(Fine != null);
        Fine?.Save(w);
    }

    /// <summary>Whether a saved map (its bytes) was built and written as today's are. One that wasn't is no damaged one: it is only not used.</summary>
    public static bool IsCurrent(ReadOnlySpan<byte> saved)
        => saved.Length >= 6 && BinaryPrimitives.ReadUInt32LittleEndian(saved) == Magic && BinaryPrimitives.ReadUInt16LittleEndian(saved[4..]) == Version;

    /// <summary>
    /// Reads a map written by <see cref="Save"/>; it answers every request exactly as the one written did. A cut-off
    /// or damaged file throws <see cref="InvalidDataException"/>, and the sizes its header claims are checked against
    /// the bytes there are before anything is made from them.
    /// </summary>
    public static AirMap Load(Stream stream)
    {
        if (!stream.CanSeek)
        {
            var copy = new MemoryStream();
            stream.CopyTo(copy);
            copy.Position = 0;
            stream = copy;
        }
        try
        {
            return Read(stream);
        }
        catch (EndOfStreamException e)
        {
            throw new InvalidDataException("The flight map is cut off.", e);
        }
    }

    private static AirMap Read(Stream stream)
    {
        using var r = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        if (r.ReadUInt32() != Magic) throw new InvalidDataException("Not a flight map.");
        var version = r.ReadUInt16();
        if (version != Version) throw new InvalidDataException($"Flight map version {version}; this build reads version {Version}.");
        var settings = new AirSettings
        {
            Cell = r.ReadSingle(),
            Widen = r.ReadInt32(),
            Margin = r.ReadSingle(),
            MinGap = r.ReadSingle(),
            Headroom = r.ReadSingle(),
            HeightStep = r.ReadSingle(),
            Fine = r.ReadSingle(),
            HalfWidth = r.ReadSingle(),
            FineMargin = r.ReadSingle(),
            FineGap = r.ReadSingle(),
            FineGain = r.ReadSingle(),
            FineReach = r.ReadSingle(),
            SearchLimit = r.ReadInt32(),
            SnapReach = r.ReadSingle(),
            SnapRegion = r.ReadInt32(),
        };
        float originX = r.ReadSingle(), originZ = r.ReadSingle();
        int width = r.ReadInt32(), depth = r.ReadInt32();
        float yLow = r.ReadSingle(), step = r.ReadSingle();
        var top = r.ReadUInt16();
        var count = r.ReadInt32();
        if (width <= 0 || depth <= 0 || (long)width * depth > int.MaxValue - 1 || count < 0 || !(settings.Cell > 0) || !(step > 0))
            throw new InvalidDataException("The flight map's header is damaged.");
        // Every column takes at least a byte, and every stretch but a column's first at least one more.
        var left = stream.Length - stream.Position;
        if ((long)width * depth > left || count > (long)width * depth + left)
            throw new InvalidDataException("The flight map is cut off or its header is damaged.");

        var first = new int[width * depth + 1];
        var low = new ushort[count];
        var high = new ushort[count];
        var flags = new byte[count];
        int Number()
        {
            uint bits = 0;
            for (var shift = 0; shift < 35; shift += 7)
            {
                var b = r.ReadByte();
                bits |= (uint)(b & 0x7F) << shift;
                if (b < 0x80) return (int)(bits >> 1) ^ -(int)(bits & 1);
            }
            throw new InvalidDataException("The flight map is damaged.");
        }
        int at = 0, before = 0, beforeCount = 0;
        for (var column = 0; column < first.Length - 1; column++)
        {
            first[column] = at;
            var head = r.ReadByte();
            var n = head & 7;
            if (n == 7) n = Number();
            if (n < 0 || at + n > count) throw new InvalidDataException("The flight map is damaged.");
            for (var k = 0; k < n; k++)
            {
                var i = at + k;
                flags[i] = k == 0 ? (byte)(head >> 3 & FlagMask) : r.ReadByte();
                var known = k < beforeCount;
                low[i] = (flags[i] & OpenBelowBit) != 0 ? (ushort)0 : (ushort)(Number() + (known ? low[before + k] : 0));
                high[i] = (flags[i] & OpenAboveBit) != 0 ? top : (ushort)(Number() + (known ? high[before + k] : 0));
            }
            before = at;
            beforeCount = n;
            at += n;
        }
        first[^1] = at;
        if (at != count) throw new InvalidDataException("The flight map is damaged.");
        var fine = r.ReadBoolean() ? AirFine.Load(r, width * depth) : null;
        return new AirMap(settings, originX, originZ, width, depth, yLow, step, top, first, low, high, flags, fine);
    }
}
