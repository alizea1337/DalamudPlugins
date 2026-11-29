using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Air;

/// <summary>What a triangle is to someone flying.</summary>
public enum AirSolid : byte
{
    /// <summary>Flown through: it only stops walkers, or it is a marker.</summary>
    None,
    /// <summary>Stops a flyer.</summary>
    Solid,
    /// <summary>The top of water one can dive into: not solid, but air ends and water begins there.</summary>
    Water,
}

/// <summary>Which way a triangle faces, as far as the map cares.</summary>
public enum AirFacing : byte
{
    /// <summary>Upright, or a sheet that only bars the way (see <see cref="AirMapBuilder.Facing"/>): says nothing about what is above or below.</summary>
    Side,
    /// <summary>Up: a floor. Below it is the inside of the ground.</summary>
    Up,
    /// <summary>Down: a ceiling, or the underside of something.</summary>
    Down,
}

/// <summary>What the builder counted on the way: how the game's triangles face, what the facing rule made of the gaps, how long each step took.</summary>
public sealed class AirBuildStats
{
    /// <summary>Solid triangles by where they come from (<see cref="ColliderOrigin"/>) and how they face (<see cref="AirFacing"/>).</summary>
    public readonly long[,] Facing = new long[4, 3];
    /// <summary>The same for fairly flat triangles only (within 45° of level): the ones whose facing can't be an accident.</summary>
    public readonly long[,] FlatFacing = new long[4, 3];
    public long SolidTriangles, WaterTriangles, PassedTriangles, OutsideTriangles;
    /// <summary>Solid triangles that carry none of the three bits which seem to say whom a surface stops (kept solid all the same).</summary>
    public long UnmarkedTriangles;
    /// <summary>Placements (and their triangles) that lie apart from the zone and were left off the map.</summary>
    public int FarPlacements;
    public long FarTriangles;

    public int Columns, SolidColumns, Spans;
    /// <summary>How many columns have no solid span, one, two and so on (the last entry: seven or more).</summary>
    public readonly int[] SpansPerColumn = new int[8];
    /// <summary>The open sky above the highest solid of a column, by the facing of that solid's top. Always free.</summary>
    public readonly int[] SkyOver = new int[3];
    /// <summary>The space below the lowest solid of a column, by the facing of that solid's underside. Never free where it faces up.</summary>
    public readonly int[] Under = new int[3];
    /// <summary>Of those that don't face up: shut all the same, because the column has ground and the underside is not the ground's own (a rock sunk into the ground).</summary>
    public int UnderSunk;
    /// <summary>Gaps between two solids high enough to fly in: free; shut because the floor is the back of an underside; because the ceiling is the underside of a floor; both.</summary>
    public int GapsFree, GapsBadFloor, GapsBadCeiling, GapsBadBoth;
    /// <summary>Gaps between two solids too low to fly in.</summary>
    public int GapsLow;
    /// <summary>Stretches of free space before widening, and after everything.</summary>
    public int FreeBefore, Places;

    public double RasterMs, ClassifyMs, WidenMs, FinishMs, RegionMs, TotalMs;
    /// <summary>The most the builder held at once beside the scene, in bytes (its span lists).</summary>
    public long PeakBytes;
}

/// <summary>
/// Builds the flight map of a zone from its triangles. In short: every solid triangle is cut along the columns it
/// crosses and leaves a span (lowest to highest height) in each; the gaps between a column's spans are free or not
/// by the way the surfaces round them face; free space is then cut back to what is free in the neighbouring columns
/// too, so that it keeps away from walls; water splits it into air above and water below.
/// </summary>
public static class AirMapBuilder
{
    /// <summary>A triangle within about one degree of upright faces neither up nor down.</summary>
    private const float Upright = 0.02f;
    /// <summary>Spans this close in height are one.</summary>
    private const float Touch = 0.05f;
    /// <summary>A top counts as a floor when a floor lies this close under its highest point (likewise undersides).</summary>
    private const float Near = 0.25f;
    /// <summary>The zone's own extent is found on a grid of this many yalms.</summary>
    private const float Tile = 64f;
    /// <summary>Pieces of the zone no further apart than this many tiles belong together.</summary>
    private const int Bridge = 3;

    public static AirMap Build(ZoneScene scene, AirSettings? settings = null) => Build(scene, settings, out _);

    public static AirMap Build(ZoneScene scene, AirSettings? settings, out AirBuildStats stats)
    {
        settings ??= new AirSettings();
        if (!(settings.Cell > 0.1f) || settings.Widen < 0 || settings.Margin < 0 || !(settings.HeightStep > 0))
            throw new ArgumentException("Flight map settings out of range.", nameof(settings));
        stats = new AirBuildStats();
        var total = Stopwatch.StartNew();
        var clock = Stopwatch.StartNew();

        var (minX, minZ, maxX, maxZ) = Extent(scene, stats);
        var cell = settings.Cell;
        var width = Math.Max(1, (int)MathF.Ceiling((maxX - minX) / cell));
        var depth = Math.Max(1, (int)MathF.Ceiling((maxZ - minZ) / cell));
        var solid = new SpanGrid(width * depth, ground: true);
        SpanGrid? water = null;
        var raster = new Raster(minX, minZ, width, depth, cell);

        var corners = Array.Empty<Vector3>();
        var rect = new Box3(new Vector3(minX, float.NegativeInfinity, minZ), new Vector3(maxX, float.PositiveInfinity, maxZ));
        for (var index = 0; index < scene.Instances.Count; index++)
        {
            var at = scene.Instances[index];
            var mesh = scene.Meshes[at.Mesh];
            if (at.Bounds.IsEmpty) continue;
            if (!at.Bounds.Touches(rect))
            {
                stats.FarPlacements++;
                stats.FarTriangles += mesh.TriangleCount;
                continue;
            }
            if (corners.Length < mesh.Vertices.Length) corners = new Vector3[Math.Max(mesh.Vertices.Length, corners.Length * 2)];
            var world = at.World;
            for (var v = 0; v < mesh.Vertices.Length; v++) corners[v] = Vector3.Transform(mesh.Vertices[v], world);
            var mirrored = at.Mirrored;
            var sheet = IsSheet(mesh, at.Origin);
            var origin = (int)at.Origin;
            var ix = mesh.Indices;
            var materials = mesh.Materials;
            for (var t = 0; t < materials.Length; t++)
            {
                var material = at.Material(materials[t]);
                var kind = Kind(material, at.Origin);
                if (kind == AirSolid.None)
                {
                    stats.PassedTriangles++;
                    continue;
                }
                ref readonly var a = ref corners[ix[t * 3]];
                ref readonly var b = ref corners[ix[t * 3 + (mirrored ? 2 : 1)]];
                ref readonly var c = ref corners[ix[t * 3 + (mirrored ? 1 : 2)]];
                if (kind == AirSolid.Water)
                {
                    stats.WaterTriangles++;
                    water ??= new SpanGrid(width * depth, ground: false);
                    raster.Add(a, b, c, water, AirFacing.Side, false);
                    continue;
                }
                var facing = Facing(a, b, c, material, sheet, out var flat);
                stats.SolidTriangles++;
                stats.Facing[origin, (int)facing]++;
                if (flat) stats.FlatFacing[origin, (int)facing]++;
                if ((material & 0x7000) == 0) stats.UnmarkedTriangles++;
                if (!raster.Add(a, b, c, solid, facing, at.Origin == ColliderOrigin.Terrain)) stats.OutsideTriangles++;
            }
        }
        stats.RasterMs = clock.Elapsed.TotalMilliseconds;
        stats.Columns = width * depth;
        stats.Spans = solid.Count;
        stats.PeakBytes = solid.Bytes + (water?.Bytes ?? 0);
        clock.Restart();

        // The heights free space is stored between: a little beyond the lowest and the highest solid.
        float lowest = float.PositiveInfinity, highest = float.NegativeInfinity;
        for (var column = 0; column < solid.Head.Length; column++)
            for (var s = solid.Head[column]; s >= 0; s = solid.Pool[s].Next)
            {
                lowest = MathF.Min(lowest, solid.Pool[s].Lo);
                highest = MathF.Max(highest, solid.Pool[s].Hi);
            }
        if (lowest > highest) lowest = highest = 0;
        var yLow = lowest - settings.Headroom;
        var yHigh = highest + settings.Headroom;
        var step = MathF.Max(settings.HeightStep, (yHigh - yLow) / 65000f);
        var top = (ushort)MathF.Floor((yHigh - yLow) / step);

        var free = Classify(solid, settings, stats);
        stats.FreeBefore = free.Count;
        stats.ClassifyMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();

        for (var pass = 0; pass < settings.Widen; pass++)
        {
            free = Narrow(free, width, depth, 1);
            free = Narrow(free, width, depth, width);
        }
        stats.WidenMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();

        var first = new int[width * depth + 1];
        var low = new List<ushort>(free.Count);
        var high = new List<ushort>(free.Count);
        var flags = new List<byte>(free.Count);
        bool Emit(float floor, float ceiling, uint bits)
        {
            int lo = 0, hi = top;
            if (float.IsNegativeInfinity(floor)) bits |= AirMap.OpenBelowBit;
            else lo = Math.Max(0, (int)MathF.Ceiling((floor + settings.Margin - yLow) / step));
            if (float.IsPositiveInfinity(ceiling)) bits |= AirMap.OpenAboveBit;
            else hi = Math.Min(top, (int)MathF.Floor((ceiling - settings.Margin - yLow) / step));
            if (hi < lo) return false;
            low.Add((ushort)lo);
            high.Add((ushort)hi);
            flags.Add((byte)bits);
            return true;
        }
        for (var column = 0; column < width * depth; column++)
        {
            first[column] = low.Count;
            for (var i = free.First[column]; i < free.First[column + 1]; i++)
            {
                float floor = free.Lo[i], ceiling = free.Hi[i];
                if (ceiling - floor < settings.MinGap) continue;
                // The highest water whose top lies inside this stretch splits it: water below, air above.
                var sheet = -1;
                if (water != null)
                    for (var s = water.Head[column]; s >= 0; s = water.Pool[s].Next)
                        if (water.Pool[s].Lo < ceiling && water.Pool[s].Hi > floor) sheet = s;
                if (sheet < 0)
                {
                    Emit(floor, ceiling, 0);
                    continue;
                }
                float under = MathF.Min(water!.Pool[sheet].Lo, ceiling), over = MathF.Max(water.Pool[sheet].Hi, floor);
                var dived = under - floor >= settings.MinGap && Emit(floor, under, AirMap.WaterBit);
                var flown = ceiling - over >= settings.MinGap && Emit(over, ceiling, 0);
                if (dived && flown) flags[^2] |= (byte)AirMap.PairAboveBit;
            }
        }
        first[width * depth] = low.Count;
        stats.Places = low.Count;
        stats.FinishMs = clock.Elapsed.TotalMilliseconds;
        clock.Restart();

        var map = new AirMap(settings, minX, minZ, width, depth, yLow, step, top, first, low.ToArray(), high.ToArray(), flags.ToArray());
        stats.RegionMs = clock.Elapsed.TotalMilliseconds;
        stats.TotalMs = total.Elapsed.TotalMilliseconds;
        return map;
    }

    /// <summary>
    /// What a triangle with this material is to a flyer. Everything is solid unless the material says a flyer
    /// passes (see <see cref="Surfaces"/>); water one can dive into is its own kind. Colliders the game switches on
    /// and off are solid when the scene holds them: whoever built the scene decided they are there.
    /// </summary>
    public static AirSolid Kind(ulong material, ColliderOrigin origin)
    {
        var surface = Surfaces.Of(material, origin);
        if ((surface & Surface.DiveWater) != 0) return AirSolid.Water;
        return (surface & Surface.FlyThrough) != 0 ? AirSolid.None : AirSolid.Solid;
    }

    /// <summary>
    /// Which way a solid triangle faces. Two kinds of surface never count as floor or ceiling, whichever way they
    /// lie: the wall round a zone (some zones have a lid and a bottom of it, single sheets that would otherwise
    /// make the whole zone "under the ground") and any flat invisible sheet. They bar the way and that is all.
    /// </summary>
    public static AirFacing Facing(in Vector3 a, in Vector3 b, in Vector3 c, ulong material, bool sheet, out bool flat)
    {
        flat = false;
        if (sheet || (material & Surfaces.KindMask) == Surfaces.KindZoneWall) return AirFacing.Side;
        float ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z, vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
        float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
        var length = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
        if (!(MathF.Abs(ny) > Upright * length)) return AirFacing.Side;
        flat = MathF.Abs(ny) > 0.7071f * length;
        return ny > 0 ? AirFacing.Up : AirFacing.Down;
    }

    /// <summary>An invisible collider without thickness: a wall or a lid, not a body.</summary>
    public static bool IsSheet(ColliderMesh mesh, ColliderOrigin origin)
    {
        if (origin != ColliderOrigin.Invisible) return false;
        var size = mesh.Bounds.Size;
        return MathF.Min(size.X, MathF.Min(size.Y, size.Z)) < 1e-4f;
    }

    /// <summary>
    /// Where the zone really is. Zones carry scenery far outside (rocks on the horizon, a second coast) that nobody
    /// reaches; a grid over all of it would be mostly empty. The zone's placements are marked on a coarse grid,
    /// marks close to each other are joined, and the group holding the most triangles is the zone. One tile of
    /// empty space is left round it.
    /// </summary>
    private static (float MinX, float MinZ, float MaxX, float MaxZ) Extent(ZoneScene scene, AirBuildStats stats)
    {
        var bounds = scene.Bounds;
        if (bounds.IsEmpty) return (-Tile, -Tile, Tile, Tile);
        int x0 = (int)MathF.Floor(bounds.Min.X / Tile), z0 = (int)MathF.Floor(bounds.Min.Z / Tile);
        int w = (int)MathF.Floor(bounds.Max.X / Tile) - x0 + 1, d = (int)MathF.Floor(bounds.Max.Z / Tile) - z0 + 1;
        if ((long)w * d > 4_000_000) throw new InvalidOperationException("The zone's bounds are too large for a flight map.");
        var weight = new long[w * d];
        var marked = new bool[w * d];
        foreach (var at in scene.Instances)
        {
            if (at.Bounds.IsEmpty) continue;
            var centre = at.Bounds.Centre;
            weight[((int)MathF.Floor(centre.Z / Tile) - z0) * w + (int)MathF.Floor(centre.X / Tile) - x0] += scene.Meshes[at.Mesh].TriangleCount;
            int ax = (int)MathF.Floor(at.Bounds.Min.X / Tile) - x0, bx = (int)MathF.Floor(at.Bounds.Max.X / Tile) - x0;
            int az = (int)MathF.Floor(at.Bounds.Min.Z / Tile) - z0, bz = (int)MathF.Floor(at.Bounds.Max.Z / Tile) - z0;
            for (var z = az; z <= bz; z++)
                for (var x = ax; x <= bx; x++) marked[z * w + x] = true;
        }

        var group = new int[w * d];
        Array.Fill(group, -1);
        var stack = new Stack<int>();
        long bestWeight = -1;
        var best = (X0: 0, Z0: 0, X1: w - 1, Z1: d - 1);
        var groups = 0;
        for (var seed = 0; seed < marked.Length; seed++)
        {
            if (!marked[seed] || group[seed] >= 0) continue;
            long sum = 0;
            var box = (X0: int.MaxValue, Z0: int.MaxValue, X1: int.MinValue, Z1: int.MinValue);
            group[seed] = groups;
            stack.Push(seed);
            while (stack.Count > 0)
            {
                var tile = stack.Pop();
                int tx = tile % w, tz = tile / w;
                sum += weight[tile];
                box = (Math.Min(box.X0, tx), Math.Min(box.Z0, tz), Math.Max(box.X1, tx), Math.Max(box.Z1, tz));
                for (var z = Math.Max(0, tz - Bridge); z <= Math.Min(d - 1, tz + Bridge); z++)
                    for (var x = Math.Max(0, tx - Bridge); x <= Math.Min(w - 1, tx + Bridge); x++)
                    {
                        var next = z * w + x;
                        if (!marked[next] || group[next] >= 0) continue;
                        group[next] = groups;
                        stack.Push(next);
                    }
            }
            if (sum > bestWeight)
            {
                bestWeight = sum;
                best = box;
            }
            groups++;
        }
        return ((x0 + best.X0 - 1) * Tile, (z0 + best.Z0 - 1) * Tile, (x0 + best.X1 + 2) * Tile, (z0 + best.Z1 + 2) * Tile);
    }

    /// <summary>
    /// Decides for every gap of every column whether it is free, by the facing rule: the open sky above a column's
    /// highest solid is always free; a gap between two solids is free when what closes it below is a floor and what
    /// closes it above is a ceiling; the space under a column's lowest solid is free when that solid's underside is
    /// a real underside and, where the column has ground, the ground's own (the underside of a floating island, not
    /// of a rock sunk into the ground, under which there is only the inside of the world). A solid that faces
    /// neither way is looked through to the next one beyond it.
    /// </summary>
    private static FreeSet Classify(SpanGrid solid, AirSettings settings, AirBuildStats stats)
    {
        var free = new FreeSet(solid.Head.Length, solid.Head.Length + solid.Count / 2);
        var tops = new List<AirFacing>();
        var unders = new List<AirFacing>();
        var spans = new List<int>();
        for (var column = 0; column < solid.Head.Length; column++)
        {
            free.First[column] = free.Count;
            var head = solid.Head[column];
            if (head < 0)
            {
                stats.SpansPerColumn[0]++;
                free.Add(float.NegativeInfinity, float.PositiveInfinity);
                continue;
            }
            stats.SolidColumns++;
            spans.Clear();
            tops.Clear();
            unders.Clear();
            for (var s = head; s >= 0; s = solid.Pool[s].Next)
            {
                ref readonly var span = ref solid.Pool[s];
                spans.Add(s);
                bool up = span.TopUp > float.NegativeInfinity, down = span.TopDown > float.NegativeInfinity;
                tops.Add(!up && !down ? AirFacing.Side : up && span.TopUp >= span.TopDown - Near ? AirFacing.Up : AirFacing.Down);
                unders.Add(!up && !down ? AirFacing.Side : down && span.BotDown <= span.BotUp + Near ? AirFacing.Down : AirFacing.Up);
            }
            var last = spans.Count - 1;
            stats.SpansPerColumn[Math.Min(7, spans.Count)]++;

            // Looking through solids that face neither way.
            AirFacing Below(int gap)
            {
                for (var s = gap - 1; s >= 0; s--)
                    if (tops[s] != AirFacing.Side) return tops[s];
                return AirFacing.Side;
            }
            AirFacing Above(int gap)
            {
                for (var s = gap; s <= last; s++)
                    if (unders[s] != AirFacing.Side) return unders[s];
                return AirFacing.Side;
            }

            var under = Above(0);
            stats.Under[(int)under]++;
            var lowest = solid.Pool[spans[0]].Lo;
            if (under != AirFacing.Up && solid.GroundFloor![column] < float.PositiveInfinity && !(solid.GroundUnder![column] <= lowest + Near))
            {
                stats.UnderSunk++;
                under = AirFacing.Up;
            }
            if (under != AirFacing.Up) free.Add(float.NegativeInfinity, lowest);
            for (var gap = 1; gap <= last; gap++)
            {
                float floor = solid.Pool[spans[gap - 1]].Hi, ceiling = solid.Pool[spans[gap]].Lo;
                if (ceiling - floor < settings.MinGap)
                {
                    stats.GapsLow++;
                    continue;
                }
                bool badFloor = Below(gap) == AirFacing.Down, badCeiling = Above(gap) == AirFacing.Up;
                if (badFloor && badCeiling) stats.GapsBadBoth++;
                else if (badFloor) stats.GapsBadFloor++;
                else if (badCeiling) stats.GapsBadCeiling++;
                else
                {
                    stats.GapsFree++;
                    free.Add(floor, ceiling);
                }
            }
            stats.SkyOver[(int)Below(last + 1)]++;
            free.Add(solid.Pool[spans[last]].Hi, float.PositiveInfinity);
        }
        free.First[solid.Head.Length] = free.Count;
        return free;
    }

    /// <summary>
    /// Cuts every column's free space back to what is also free in the column before and the column after it along
    /// one axis (<paramref name="stride"/> 1 for X, the grid's width for Z). Done along both axes this widens solid
    /// by one column all round. Beyond the map's edge nothing is free.
    /// </summary>
    private static FreeSet Narrow(FreeSet from, int width, int depth, int stride)
    {
        var columns = width * depth;
        var into = new FreeSet(columns, from.Count);
        var scratch = new FreeSet(1, 16);
        for (var column = 0; column < columns; column++)
        {
            into.First[column] = into.Count;
            bool hasBefore, hasAfter;
            if (stride == 1)
            {
                var x = column % width;
                hasBefore = x > 0;
                hasAfter = x < width - 1;
            }
            else
            {
                hasBefore = column >= width;
                hasAfter = column < columns - width;
            }
            if (!hasBefore || !hasAfter) continue;
            int a = from.First[column - stride], aEnd = from.First[column - stride + 1];
            int b = from.First[column], bEnd = from.First[column + 1];
            int c = from.First[column + stride], cEnd = from.First[column + stride + 1];
            if (a == aEnd || b == bEnd || c == cEnd) continue;
            // The usual case first: all three are open from bottom to top.
            if (aEnd - a == 1 && bEnd - b == 1 && cEnd - c == 1)
            {
                float lo = MathF.Max(from.Lo[a], MathF.Max(from.Lo[b], from.Lo[c])), hi = MathF.Min(from.Hi[a], MathF.Min(from.Hi[b], from.Hi[c]));
                if (lo < hi) into.Add(lo, hi);
                continue;
            }
            scratch.Count = 0;
            Meet(from, a, aEnd, from, b, bEnd, scratch);
            Meet(scratch, 0, scratch.Count, from, c, cEnd, into);
        }
        into.First[columns] = into.Count;
        return into;
    }

    /// <summary>What two rising lists of stretches have in common.</summary>
    private static void Meet(FreeSet left, int a, int aEnd, FreeSet right, int b, int bEnd, FreeSet into)
    {
        while (a < aEnd && b < bEnd)
        {
            float lo = MathF.Max(left.Lo[a], right.Lo[b]), hi = MathF.Min(left.Hi[a], right.Hi[b]);
            if (lo < hi) into.Add(lo, hi);
            if (left.Hi[a] < right.Hi[b]) a++;
            else b++;
        }
    }

    /// <summary>Stretches of free space per column, as plain heights; what the builder works on before the map's own form.</summary>
    private sealed class FreeSet
    {
        public readonly int[] First;
        public float[] Lo, Hi;
        public int Count;

        public FreeSet(int columns, int room)
        {
            First = new int[columns + 1];
            Lo = new float[Math.Max(room, 16)];
            Hi = new float[Math.Max(room, 16)];
        }

        public void Add(float lo, float hi)
        {
            if (Count == Lo.Length)
            {
                Array.Resize(ref Lo, Count * 2);
                Array.Resize(ref Hi, Count * 2);
            }
            Lo[Count] = lo;
            Hi[Count++] = hi;
        }
    }

    /// <summary>
    /// The solid of every column as a rising list of spans. A new span that touches others becomes one with them.
    /// Beside its lowest and highest height a span keeps how high its floors and its undersides reach and how low,
    /// which is what tells how its top and its underside face.
    /// </summary>
    private sealed class SpanGrid
    {
        public struct Span
        {
            public float Lo, Hi;
            /// <summary>The highest point of any triangle in it that faces up, and of any that faces down.</summary>
            public float TopUp, TopDown;
            /// <summary>The lowest point of any triangle in it that faces up, and of any that faces down.</summary>
            public float BotUp, BotDown;
            public int Next;
        }

        public readonly int[] Head;
        public Span[] Pool = new Span[1 << 16];
        /// <summary>Per column the lowest point of the ground's own floors and of its own undersides (infinite where it has none).</summary>
        public readonly float[]? GroundFloor, GroundUnder;
        private int used, spare = -1;

        public SpanGrid(int columns, bool ground)
        {
            Head = new int[columns];
            Array.Fill(Head, -1);
            if (!ground) return;
            GroundFloor = new float[columns];
            GroundUnder = new float[columns];
            Array.Fill(GroundFloor, float.PositiveInfinity);
            Array.Fill(GroundUnder, float.PositiveInfinity);
        }

        public int Count { get; private set; }
        public long Bytes => Head.Length * 4L + Pool.Length * 28L + (GroundFloor == null ? 0 : Head.Length * 8L);

        public void Add(int column, float lo, float hi, AirFacing facing, bool ground)
        {
            if (ground && GroundFloor != null)
            {
                if (facing == AirFacing.Up) GroundFloor[column] = MathF.Min(GroundFloor[column], lo);
                else if (facing == AirFacing.Down) GroundUnder![column] = MathF.Min(GroundUnder[column], lo);
            }

            float topUp = float.NegativeInfinity, topDown = float.NegativeInfinity, botUp = float.PositiveInfinity, botDown = float.PositiveInfinity;
            if (facing == AirFacing.Up)
            {
                topUp = hi;
                botUp = lo;
            }
            else if (facing == AirFacing.Down)
            {
                topDown = hi;
                botDown = lo;
            }

            int before = -1, at = Head[column];
            while (at >= 0)
            {
                ref var span = ref Pool[at];
                if (span.Hi < lo - Touch)
                {
                    before = at;
                    at = span.Next;
                    continue;
                }
                if (span.Lo > hi + Touch) break;
                // Fully inside one that already says everything this one would: the usual case on flat ground.
                lo = MathF.Min(lo, span.Lo);
                hi = MathF.Max(hi, span.Hi);
                topUp = MathF.Max(topUp, span.TopUp);
                topDown = MathF.Max(topDown, span.TopDown);
                botUp = MathF.Min(botUp, span.BotUp);
                botDown = MathF.Min(botDown, span.BotDown);
                var next = span.Next;
                span.Next = spare;
                spare = at;
                Count--;
                if (before < 0) Head[column] = next;
                else Pool[before].Next = next;
                at = next;
            }

            int slot;
            if (spare >= 0)
            {
                slot = spare;
                spare = Pool[slot].Next;
            }
            else
            {
                if (used == Pool.Length) Array.Resize(ref Pool, used * 2);
                slot = used++;
            }
            Pool[slot] = new Span { Lo = lo, Hi = hi, TopUp = topUp, TopDown = topDown, BotUp = botUp, BotDown = botDown, Next = at };
            if (before < 0) Head[column] = slot;
            else Pool[before].Next = slot;
            Count++;
        }
    }

    /// <summary>Cuts triangles along the grid and hands each column the heights of its piece.</summary>
    private sealed class Raster
    {
        private readonly float originX, originZ, cell, inv;
        private readonly int width, depth;
        // A triangle cut by four straight lines has at most seven corners. Five such shapes are in use at once.
        private readonly Vector3[] work = new Vector3[5 * 8];

        public Raster(float originX, float originZ, int width, int depth, float cell)
        {
            this.originX = originX;
            this.originZ = originZ;
            this.width = width;
            this.depth = depth;
            this.cell = cell;
            inv = 1f / cell;
        }

        /// <summary>False when the triangle lies wholly off the grid.</summary>
        public bool Add(in Vector3 a, in Vector3 b, in Vector3 c, SpanGrid grid, AirFacing facing, bool ground)
        {
            float minX = MathF.Min(a.X, MathF.Min(b.X, c.X)), maxX = MathF.Max(a.X, MathF.Max(b.X, c.X));
            float minZ = MathF.Min(a.Z, MathF.Min(b.Z, c.Z)), maxZ = MathF.Max(a.Z, MathF.Max(b.Z, c.Z));
            int x0 = (int)MathF.Floor((minX - originX) * inv), x1 = (int)MathF.Floor((maxX - originX) * inv);
            int z0 = (int)MathF.Floor((minZ - originZ) * inv), z1 = (int)MathF.Floor((maxZ - originZ) * inv);
            if (x1 < 0 || z1 < 0 || x0 >= width || z0 >= depth) return false;
            if (x0 == x1 && z0 == z1)
            {
                grid.Add(z0 * width + x0, MathF.Min(a.Y, MathF.Min(b.Y, c.Y)), MathF.Max(a.Y, MathF.Max(b.Y, c.Y)), facing, ground);
                return true;
            }

            Span<Vector3> rest = work.AsSpan(0, 8), spare = work.AsSpan(8, 8), row = work.AsSpan(16, 8), rowSpare = work.AsSpan(24, 8), piece = work.AsSpan(32, 8);
            rest[0] = a;
            rest[1] = b;
            rest[2] = c;
            var restCount = 3;
            int zFrom = Math.Max(z0, 0), zTo = Math.Min(z1, depth - 1);
            if (zFrom > z0)
            {
                // What lies before the grid's first row is cut away.
                Split(rest, restCount, piece, out _, spare, out restCount, originZ + zFrom * cell, 2);
                var swap = rest;
                rest = spare;
                spare = swap;
            }
            for (var z = zFrom; z <= zTo && restCount >= 3; z++)
            {
                Split(rest, restCount, row, out var rowCount, spare, out restCount, originZ + (z + 1) * cell, 2);
                var swap = rest;
                rest = spare;
                spare = swap;
                if (rowCount < 3) continue;

                float rowMin = row[0].X, rowMax = row[0].X;
                for (var i = 1; i < rowCount; i++)
                {
                    rowMin = MathF.Min(rowMin, row[i].X);
                    rowMax = MathF.Max(rowMax, row[i].X);
                }
                int rx0 = (int)MathF.Floor((rowMin - originX) * inv), rx1 = (int)MathF.Floor((rowMax - originX) * inv);
                if (rx1 < 0 || rx0 >= width) continue;
                int xFrom = Math.Max(rx0, 0), xTo = Math.Min(rx1, width - 1);
                Span<Vector3> strip = row, stripSpare = rowSpare;
                if (xFrom > rx0)
                {
                    Split(strip, rowCount, piece, out _, stripSpare, out rowCount, originX + xFrom * cell, 0);
                    var s = strip;
                    strip = stripSpare;
                    stripSpare = s;
                }
                for (var x = xFrom; x <= xTo && rowCount >= 3; x++)
                {
                    Split(strip, rowCount, piece, out var pieceCount, stripSpare, out rowCount, originX + (x + 1) * cell, 0);
                    var s = strip;
                    strip = stripSpare;
                    stripSpare = s;
                    if (pieceCount < 3) continue;
                    float lo = piece[0].Y, hi = piece[0].Y;
                    for (var i = 1; i < pieceCount; i++)
                    {
                        lo = MathF.Min(lo, piece[i].Y);
                        hi = MathF.Max(hi, piece[i].Y);
                    }
                    grid.Add(z * width + x, lo, hi, facing, ground);
                }
            }
            return true;
        }

        /// <summary>
        /// Cuts a flat shape in two along the line where the X (axis 0) or Z (axis 2) is <paramref name="at"/>: the
        /// part before the line and the part after it. Corners on the line itself go to both.
        /// </summary>
        private static void Split(Span<Vector3> shape, int count, Span<Vector3> before, out int beforeCount, Span<Vector3> after, out int afterCount, float at, int axis)
        {
            beforeCount = 0;
            afterCount = 0;
            var previous = shape[count - 1];
            var previousSide = at - (axis == 0 ? previous.X : previous.Z);
            for (var i = 0; i < count; i++)
            {
                var corner = shape[i];
                var side = at - (axis == 0 ? corner.X : corner.Z);
                if ((previousSide > 0 && side < 0) || (previousSide < 0 && side > 0))
                {
                    var crossing = previous + (corner - previous) * (previousSide / (previousSide - side));
                    before[beforeCount++] = crossing;
                    after[afterCount++] = crossing;
                }
                if (side >= 0) before[beforeCount++] = corner;
                if (side <= 0) after[afterCount++] = corner;
                previous = corner;
                previousSide = side;
            }
        }
    }
}
