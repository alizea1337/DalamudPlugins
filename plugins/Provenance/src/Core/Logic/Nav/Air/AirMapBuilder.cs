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
    /// <summary>
    /// Gaps between two solids high enough to fly in: free under a real ceiling; free under the underside of a floor
    /// (a level of the zone that lies under another one whose underside nobody modelled); shut because what closes
    /// them below is no floor (the back of an underside: the inside of something solid; or a floor nobody can be on).
    /// </summary>
    public int GapsFree, GapsRoofed, GapsBadFloor;
    /// <summary>Solid triangles that face up but are no floor to be on (see <see cref="Surfaces.IsDeadFloor"/>).</summary>
    public long DeadFloorTriangles;
    /// <summary>Gaps between two solids too low to fly in.</summary>
    public int GapsLow;
    /// <summary>Stretches of free space before widening, after everything, and of those the ones kept for the points the map was built for.</summary>
    public int FreeBefore, Places, Kept;

    /// <summary>
    /// A spot to explain: set before building, and <see cref="Watched"/> then tells what the builder found in the
    /// column there and in the eight round it (their spans, how each faces, what became of each gap).
    /// </summary>
    public System.Numerics.Vector2? Watch;
    public readonly List<string> Watched = new();

    public double RasterMs, ClassifyMs, WidenMs, FinishMs, KeepMs, FineMs, RegionMs, TotalMs;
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
    /// <summary>A bit used only while building: free space with a water top somewhere above it (<see cref="UnderWaterTop"/>).</summary>
    private const byte Covered = 128;
    /// <summary>
    /// Rock over free space must begin this far under the water's top for the space to count as part of that water. Many shores have a
    /// thin lid a hand's breadth under the surface, and nobody knows whether one can swim under those.
    /// </summary>
    private const float DeepRoof = 12f;
    /// <summary>
    /// An unseen collider lying wholly in water one can dive into doesn't stop a diver when it is a lid this wide both ways (<see cref="LidSpan"/>):
    /// one the game switches on and off at any depth, any other only as a lid close under the surface (<see cref="LidDepth"/>). Narrower
    /// ones are gates. Gathering points lie on lake beds in Yak T'el and the Ruby Sea where the game's own map had no water (reports of
    /// 18 and 23 December 2026) and the files alone show it: a collider only the running game has fits that. A reading, not a fact from
    /// the game, and that a diver passes one is not tried in game.
    /// </summary>
    private const float SwitchedWidth = 10f, LidWidth = 30f, LidDepth = 2f;
    /// <summary>A face within some ten degrees of level (the cosine).</summary>
    private const float LevelFace = 0.985f;

    public static AirMap Build(ZoneScene scene, AirSettings? settings = null) => Build(scene, settings, out _);

    public static AirMap Build(ZoneScene scene, AirSettings? settings, out AirBuildStats stats) => Build(scene, settings, null, out stats);

    /// <summary>
    /// Builds the map for the places that matter: only the free space that can be reached, flying or diving, from
    /// near one of the points is kept (as <see cref="AirMap.Keep"/> does, but without ever working out the rest:
    /// the sky over a zone's lid and the space outside its walls are most of a zone's free space and of no use).
    /// Without points, or when none of the ordinary points has free space near it, everything is kept.
    /// </summary>
    /// <param name="near">Where the player stands, the zone's aetherytes, the places to be flown to.</param>
    /// <param name="watch">A spot (X and Z) the builder is to explain in <see cref="AirBuildStats.Watched"/>.</param>
    /// <param name="cancel">Checked between placements and between the steps: a build that is no longer wanted ends within a few milliseconds (<see cref="OperationCanceledException"/>).</param>
    /// <param name="aetheryteSeeds">The points are placed crystals, whose centres may be inside their own collision.</param>
    /// <param name="alone">
    /// Given the map without its small columns as soon as it is there, where they are asked for: they take twice as long again or more, and all
    /// that is free without them is free with them, so it can be flown on meanwhile.
    /// </param>
    /// <exception cref="InvalidOperationException">Aetherytes were supplied but none can reach a flight region.</exception>
    public static AirMap Build(ZoneScene scene, AirSettings? settings, IReadOnlyList<Vector3>? near, out AirBuildStats stats, Vector2? watch = null,
        System.Threading.CancellationToken cancel = default, bool aetheryteSeeds = false, Action<AirMap>? alone = null)
    {
        settings ??= new AirSettings();
        if (!(settings.Cell > 0.1f) || settings.Widen < 0 || settings.Margin < 0 || !(settings.HeightStep > 0)
            || settings.Fine > 0 && !(settings.Fine <= settings.Cell && settings.HalfWidth > 0.1f && settings.FineMargin >= 0))
            throw new ArgumentException("Flight map settings out of range.", nameof(settings));
        stats = new AirBuildStats { Watch = watch };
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
        Rasterise(scene, null, raster, solid, ref water, ref corners, stats, cancel);
        corners = null!;
        stats.RasterMs = clock.Elapsed.TotalMilliseconds;
        cancel.ThrowIfCancellationRequested();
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

        var watched = -1;
        if (watch is { } spot)
        {
            int wx = (int)MathF.Floor((spot.X - minX) / cell), wz = (int)MathF.Floor((spot.Y - minZ) / cell);
            if (wx >= 0 && wx < width && wz >= 0 && wz < depth) watched = wz * width + wx;
        }
        var free = Classify(solid, settings, stats, width, watched, new FreeSet(solid.Head.Length, solid.Head.Length + solid.Count / 2));
        stats.FreeBefore = free.Count;
        var rough = settings.Fine > 0 ? Rough(solid, width, depth, settings.FineGain) : null;
        stats.ClassifyMs = clock.Elapsed.TotalMilliseconds;
        cancel.ThrowIfCancellationRequested();
        clock.Restart();

        // Two rooms are enough, turn about: what was is not looked at again.
        var room = settings.Widen > 0 ? new FreeSet(width * depth, free.Count) : null;
        for (var pass = 0; pass < settings.Widen; pass++)
        {
            Narrow(free, room!, width, depth, 1);
            Narrow(room!, free, width, depth, width);
        }
        room = null;
        stats.WidenMs = clock.Elapsed.TotalMilliseconds;
        cancel.ThrowIfCancellationRequested();
        clock.Restart();

        var first = new int[width * depth + 1];
        var most = free.Count + (water == null ? 0 : free.Count / 8); // a stretch with water in it becomes two
        var low = new List<ushort>(most);
        var high = new List<ushort>(most);
        var flags = new List<byte>(most);
        bool Emit(float floor, float ceiling, uint bits)
        {
            int lo = 0, hi = top;
            if (float.IsNegativeInfinity(floor)) bits |= AirPlaces.OpenBelowBit;
            else lo = Math.Max(0, (int)MathF.Ceiling((floor + settings.Margin - yLow) / step));
            if (float.IsPositiveInfinity(ceiling)) bits |= AirPlaces.OpenAboveBit;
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
                    Emit(floor, ceiling, water != null && UnderWaterTop(solid, water, column, floor, ceiling) ? Covered : 0u);
                    continue;
                }
                float under = MathF.Min(water!.Pool[sheet].Lo, ceiling), over = MathF.Max(water.Pool[sheet].Hi, floor);
                var dived = under - floor >= settings.MinGap && Emit(floor, under, AirPlaces.WaterBit);
                var flown = ceiling - over >= settings.MinGap && Emit(over, ceiling, 0);
                if (dived && flown) flags[^2] |= (byte)AirPlaces.PairAboveBit;
            }
        }
        first[width * depth] = low.Count;
        solid = null!;
        free = null!;
        if (water != null) FloodCovered(first, low, high, flags, width, depth, AirPlaces.JoinSteps(settings, step));
        stats.Places = low.Count;
        stats.FinishMs = clock.Elapsed.TotalMilliseconds;
        cancel.ThrowIfCancellationRequested();
        clock.Restart();

        var all = new AirPlaces.Places(minX, minZ, width, depth, first, low.ToArray(), high.ToArray(), flags.ToArray());
        var places = all;
        low = high = null!;
        flags = null!;
        water = null;
        if (near is { Count: > 0 })
            places = AirPlaces.Keep(places, near, settings, yLow, step,
                aetheryteSeeds ? point => new AetheryteCollision(scene, point, settings.SnapReach, cancel).CanReach : null);
        stats.Kept = places.Low.Length;
        stats.KeepMs = clock.Elapsed.TotalMilliseconds;
        cancel.ThrowIfCancellationRequested();
        clock.Restart();

        AirFine? fine = null;
        if (rough != null)
        {
            rough = Worth(all, places, rough, cell);
            all = null!;
            alone?.Invoke(new AirMap(settings, places.MinX, places.MinZ, places.Width, places.Depth, yLow, step, top, places.First, places.Low, places.High, places.Flags));
            fine = AirFineBuilder.Build(scene, settings, places, rough, yLow, step, top, cancel);
            stats.FineMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
        }
        var map = new AirMap(settings, places.MinX, places.MinZ, places.Width, places.Depth, yLow, step, top, places.First, places.Low, places.High, places.Flags, fine);
        stats.RegionMs = clock.Elapsed.TotalMilliseconds;
        stats.TotalMs = total.Elapsed.TotalMilliseconds;
        return map;
    }

    /// <summary>
    /// Per column whether small columns (<see cref="AirFine"/>) can gain anything there: not where the column and the eight round it hold the
    /// same surfaces, each at much the same height in all nine.
    /// </summary>
    private static bool[] Rough(SpanGrid solid, int width, int depth, float gain)
    {
        var rough = new bool[width * depth];
        Span<int> at = stackalloc int[9];
        for (var z = 0; z < depth; z++)
            for (var x = 0; x < width; x++)
            {
                var n = 0;
                for (var dz = Math.Max(0, z - 1); dz <= Math.Min(depth - 1, z + 1); dz++)
                    for (var dx = Math.Max(0, x - 1); dx <= Math.Min(width - 1, x + 1); dx++) at[n++] = solid.Head[dz * width + dx];
                while (!rough[z * width + x] && at[0] >= 0)
                {
                    float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
                    for (var i = 0; i < n; i++)
                    {
                        if (at[i] < 0)
                        {
                            hi = float.PositiveInfinity;
                            break;
                        }
                        ref readonly var span = ref solid.Pool[at[i]];
                        (lo, hi, at[i]) = (MathF.Min(lo, span.Lo), MathF.Max(hi, span.Hi), span.Next);
                    }
                    rough[z * width + x] = !(hi - lo < gain);
                }
                for (var i = 1; i < n; i++) rough[z * width + x] |= at[i] >= 0;
            }
        return rough;
    }

    /// <summary>
    /// <see cref="Rough"/> on the grid of what is kept, with the columns added whose own free space between a floor and a roof was dropped: a cave may hang
    /// together with the rest through small columns alone.
    /// </summary>
    private static bool[] Worth(AirPlaces.Places all, AirPlaces.Places kept, bool[] rough, float cell)
    {
        int dx = (int)MathF.Round((kept.MinX - all.MinX) / cell), dz = (int)MathF.Round((kept.MinZ - all.MinZ) / cell);
        const uint closed = AirPlaces.OpenAboveBit | AirPlaces.OpenBelowBit | AirPlaces.WaterBit;
        var worth = new bool[kept.Width * kept.Depth];
        for (var z = 0; z < kept.Depth; z++)
            for (var x = 0; x < kept.Width; x++)
            {
                int column = z * kept.Width + x, was = (z + dz) * all.Width + x + dx, dropped = 0;
                for (var i = all.First[was]; i < all.First[was + 1]; i++)
                    if ((all.Flags[i] & closed) == 0) dropped++;
                for (var i = kept.First[column]; i < kept.First[column + 1]; i++)
                    if ((kept.Flags[i] & closed) == 0) dropped--;
                worth[column] = rough[was] || dropped > 0;
            }
        return worth;
    }

    /// <summary>
    /// Cuts every triangle of the zone's placements (or of <paramref name="only"/> some, in rising order) along the raster's columns: what is
    /// solid into <paramref name="solid"/>, the tops of water into <paramref name="water"/>, which is made at the first one. <paramref name="corners"/> is room to work in, kept for the next call.
    /// </summary>
    internal static void Rasterise(ZoneScene scene, List<int>? only, Raster raster, SpanGrid solid, ref SpanGrid? water, ref Vector3[] corners,
        AirBuildStats stats, System.Threading.CancellationToken cancel)
    {
        var rect = raster.Bounds;
        var count = only?.Count ?? scene.Instances.Count;
        // What may be a lid under water is taken last: only then is it known where the water is, and what rock lies between.
        var lids = new List<int>();
        for (var turn = 0; turn < count + lids.Count; turn++)
        {
            if ((turn & 63) == 0) cancel.ThrowIfCancellationRequested();
            var last = turn >= count;
            var index = last ? lids[turn - count] : only?[turn] ?? turn;
            var at = scene.Instances[index];
            var mesh = scene.Meshes[at.Mesh];
            if (at.Bounds.IsEmpty) continue;
            if (!at.Bounds.Touches(rect))
            {
                stats.FarPlacements++;
                stats.FarTriangles += mesh.TriangleCount;
                continue;
            }
            // Of these the first turn takes only the water, the last one the rest.
            var span = at.Origin == ColliderOrigin.Invisible ? LidSpan(mesh, at) : 0;
            var later = !last && span > 0;
            if (later) lids.Add(index);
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
                if (later && kind != AirSolid.Water || last && kind == AirSolid.Water) continue;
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
                    water ??= new SpanGrid(solid.Head.Length, ground: false);
                    raster.Add(a, b, c, water, AirFacing.Side, false, false);
                    continue;
                }
                var facing = Facing(a, b, c, material, sheet, out var flat);
                stats.SolidTriangles++;
                stats.Facing[origin, (int)facing]++;
                if (flat) stats.FlatFacing[origin, (int)facing]++;
                if ((material & Surfaces.CollisionKinds) == 0) stats.UnmarkedTriangles++;
                var dead = facing == AirFacing.Up && Surfaces.IsDeadFloor(material);
                if (dead) stats.DeadFloorTriangles++;
                if (last && water != null && !Surfaces.IsZoneWall(material) && (Surfaces.IsSwitched(material) || span >= LidWidth))
                {
                    solid.Passes = LidIn(solid, water, at.Bounds.Max.Y, Surfaces.IsSwitched(material) ? float.PositiveInfinity : LidDepth);
                }
                if (!raster.Add(a, b, c, solid, facing, dead, at.Origin == ColliderOrigin.Terrain)) stats.OutsideTriangles++;
                solid.Passes = null;
            }
        }
    }

    /// <summary>
    /// How wide a placed mesh is both ways as a lid: the narrower side of its bounds across, where level faces cover a good part of them;
    /// 0 for a wall at any angle, a fence round a place or a dome.
    /// </summary>
    private static float LidSpan(ColliderMesh mesh, in ColliderInstance at)
    {
        var size = at.Bounds.Size;
        var span = MathF.Min(size.X, size.Z);
        if (span < SwitchedWidth) return 0;
        float up = 0, down = 0;
        for (var t = 0; t < mesh.Indices.Length; t += 3)
        {
            var a = Vector3.Transform(mesh.Vertices[mesh.Indices[t]], at.World);
            var normal = Vector3.Cross(Vector3.Transform(mesh.Vertices[mesh.Indices[t + 1]], at.World) - a, Vector3.Transform(mesh.Vertices[mesh.Indices[t + 2]], at.World) - a);
            if (MathF.Abs(normal.Y) < LevelFace * normal.Length()) continue;
            if (normal.Y > 0) up += normal.Y / 2;
            else down -= normal.Y / 2;
        }
        // Turned an eighth, a square covers half its bounds.
        return MathF.Max(up, down) >= 0.4f * size.X * size.Z ? span : 0;
    }

    private static Func<int, bool> LidIn(SpanGrid solid, SpanGrid water, float top, float deepest) => column => InWater(solid, water, column, top, deepest);

    /// <summary>
    /// Whether something whose highest point is <paramref name="top"/> lies in this column's diveable water: no further than
    /// <paramref name="deepest"/> under its surface, and with nothing solid between the two (what lies under the bed is not in the water).
    /// </summary>
    private static bool InWater(SpanGrid solid, SpanGrid water, int column, float top, float deepest)
    {
        var surface = float.PositiveInfinity;
        for (var s = water.Head[column]; s >= 0; s = water.Pool[s].Next)
            if (water.Pool[s].Hi >= top - Near) surface = MathF.Min(surface, water.Pool[s].Hi);
        if (float.IsPositiveInfinity(surface) || surface - top > deepest) return false;
        for (var s = solid.Head[column]; s >= 0; s = solid.Pool[s].Next)
            if (solid.Pool[s].Hi > top + Near && solid.Pool[s].Lo < surface - Near) return false;
        return true;
    }

    /// <summary>
    /// Whether free space without a water top of its own lies below one: under deep rock (a shelf, an arch, a sea cave), or in open water
    /// whose free stretch widening cut off below the surface, because a neighbouring column has a rock there. The column's own roof tells
    /// the two apart from a thin lid.
    /// </summary>
    private static bool UnderWaterTop(SpanGrid solid, SpanGrid water, int column, float floor, float ceiling)
    {
        var roof = float.PositiveInfinity;
        for (var s = solid.Head[column]; s >= 0; s = solid.Pool[s].Next)
            if (solid.Pool[s].Lo > floor) roof = MathF.Min(roof, solid.Pool[s].Lo);
        for (var s = water.Head[column]; s >= 0; s = water.Pool[s].Next)
        {
            var surface = water.Pool[s].Lo;
            if (surface >= ceiling && (roof >= surface || roof <= surface - DeepRoof)) return true;
        }
        return false;
    }

    /// <summary>Covered space that joins water beside it is water too, and on from there. What joins none stays air: a dry cave under a lake.</summary>
    private static void FloodCovered(int[] first, List<ushort> low, List<ushort> high, List<byte> flags, int width, int depth, int join)
    {
        var stack = new Stack<(int Place, int Column)>();
        for (var column = 0; column < width * depth; column++)
            for (var i = first[column]; i < first[column + 1]; i++)
                if ((flags[i] & AirPlaces.WaterBit) != 0) stack.Push((i, column));
        Span<int> beside = stackalloc int[4];
        while (stack.Count > 0)
        {
            var (place, at) = stack.Pop();
            AirPlaces.Beside(at, width, depth, beside);
            foreach (var next in beside)
            {
                if (next < 0) continue;
                for (var i = first[next]; i < first[next + 1]; i++)
                {
                    if ((flags[i] & Covered) == 0 || !AirPlaces.Overlap(low[i], high[i], low[place], high[place], join)) continue;
                    flags[i] = (byte)(flags[i] & ~Covered | AirPlaces.WaterBit);
                    stack.Push((i, next));
                }
            }
        }
        for (var i = 0; i < flags.Count; i++) flags[i] = (byte)(flags[i] & ~Covered);
    }

    /// <summary>
    /// What a triangle with this material is to a flyer. Everything is solid unless the material says a flyer
    /// passes (see <see cref="Surfaces"/>) or that it is a mere mark for fishing; water one can dive into is its own
    /// kind. Colliders the game switches on and off are solid when the scene holds them: whoever built the scene
    /// decided they are there.
    /// </summary>
    public static AirSolid Kind(ulong material, ColliderOrigin origin)
    {
        var surface = Surfaces.Of(material, origin);
        if ((surface & Surface.DiveWater) != 0) return AirSolid.Water;
        if (Surfaces.IsFishingMark(material)) return AirSolid.None;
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
        if (sheet || Surfaces.IsZoneWall(material)) return AirFacing.Side;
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
        // A placement reaching beyond the scene's bounds (which stop at ZoneScene.WorldLimit and leave out placements
        // that are not numbers) counts at the bounds' edge.
        int Column(float x) => Math.Clamp((int)MathF.Floor(x / Tile) - x0, 0, w - 1);
        int Row(float z) => Math.Clamp((int)MathF.Floor(z / Tile) - z0, 0, d - 1);
        foreach (var at in scene.Instances)
        {
            var b = at.Bounds;
            if (b.IsEmpty || !float.IsFinite(b.Min.X + b.Min.Y + b.Min.Z + b.Max.X + b.Max.Y + b.Max.Z)) continue;
            var centre = b.Centre;
            weight[Row(centre.Z) * w + Column(centre.X)] += scene.Meshes[at.Mesh].TriangleCount;
            int ax = Column(b.Min.X), bx = Column(b.Max.X);
            int az = Row(b.Min.Z), bz = Row(b.Max.Z);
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
    /// highest solid is always free; a gap between two solids is free when what closes it below is a floor to be on
    /// (not the back of an underside, which is the inside of something solid, and not a floor nobody can be on),
    /// whatever closes it above: zones are built in levels, and the upper level is often a floor without an
    /// underside, so the underside of a floor above does not tell the inside of the ground from the level below
    /// it; the space under a column's lowest solid is free when that solid's underside is
    /// a real underside and, where the column has ground, the ground's own (the underside of a floating island, not
    /// of a rock sunk into the ground, under which there is only the inside of the world). A solid that faces
    /// neither way is looked through to the next one beyond it.
    /// </summary>
    internal static FreeSet Classify(SpanGrid solid, AirSettings settings, AirBuildStats stats, int width, int watched, FreeSet free)
    {
        var tops = new List<AirFacing>();
        var deadTops = new List<bool>(); // the top is a floor nobody can be on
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
            deadTops.Clear();
            unders.Clear();
            for (var s = head; s >= 0; s = solid.Pool[s].Next)
            {
                ref readonly var span = ref solid.Pool[s];
                spans.Add(s);
                bool up = span.TopUp > float.NegativeInfinity, down = span.TopDown > float.NegativeInfinity, dead = span.TopDead > float.NegativeInfinity;
                var live = up && span.TopUp >= MathF.Max(span.TopDown, span.TopDead) - Near;
                tops.Add(!up && !down && !dead ? AirFacing.Side : live || (dead && span.TopDead >= span.TopDown - Near) ? AirFacing.Up : AirFacing.Down);
                deadTops.Add(!live && dead && span.TopDead >= span.TopDown - Near);
                bool hasFloor = span.BotUp < float.PositiveInfinity, hasUnder = span.BotDown < float.PositiveInfinity;
                unders.Add(!hasFloor && !hasUnder ? AirFacing.Side : hasUnder && span.BotDown <= span.BotUp + Near ? AirFacing.Down : AirFacing.Up);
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
            bool DeadBelow(int gap)
            {
                for (var s = gap - 1; s >= 0; s--)
                    if (tops[s] != AirFacing.Side) return deadTops[s];
                return false;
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
                var below = Below(gap);
                // With nothing below but sheets that only bar the way, the gap is the space under the column's lowest
                // solid over again, and free on the same terms. Over a floor nobody can be on it is free under a real
                // ceiling or the sky, but under the underside of another floor it is the inside of the ground: the
                // flat sheet under a whole zone and the zone's real ground have just that between them.
                if (below == AirFacing.Down
                    || (below == AirFacing.Up && DeadBelow(gap) && Above(gap) == AirFacing.Up)
                    || (below == AirFacing.Side && (Above(gap) == AirFacing.Up
                        || (solid.GroundFloor![column] < float.PositiveInfinity && !(solid.GroundUnder![column] <= ceiling + Near)))))
                {
                    stats.GapsBadFloor++;
                    continue;
                }
                if (Above(gap) == AirFacing.Up) stats.GapsRoofed++;
                else stats.GapsFree++;
                free.Add(floor, ceiling);
            }
            if (watched >= 0 && Math.Abs(column % width - watched % width) <= 1 && Math.Abs(column / width - watched / width) <= 1)
            {
                var text = $"column {column % width - watched % width:+0;-0;0},{column / width - watched / width:+0;-0;0}:";
                for (var s = 0; s <= last; s++)
                {
                    ref readonly var span = ref solid.Pool[spans[s]];
                    text += $" [{span.Lo:0.0}..{span.Hi:0.0} under {unders[s]} top {tops[s]}]";
                    if (s < last) text += solid.Pool[spans[s + 1]].Lo - span.Hi < settings.MinGap ? " low" : Below(s + 1) == AirFacing.Down ? " shut" : Below(s + 1) == AirFacing.Side ? " free-unless-under-ground" : DeadBelow(s + 1) ? " free-unless-roofed" : " free";
                }
                stats.Watched.Add(text + $"; ground floor {solid.GroundFloor![column]:0.0}, ground underside {solid.GroundUnder![column]:0.0}");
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
    private static void Narrow(FreeSet from, FreeSet into, int width, int depth, int stride)
    {
        var columns = width * depth;
        into.Clear();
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
            scratch.Clear();
            Meet(from, a, aEnd, from, b, bEnd, scratch);
            Meet(scratch, 0, scratch.Count, from, c, cEnd, into);
        }
        into.First[columns] = into.Count;
    }

    /// <summary>What two rising lists of stretches have in common.</summary>
    internal static void Meet(FreeSet left, int a, int aEnd, FreeSet right, int b, int bEnd, FreeSet into)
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
    internal sealed class FreeSet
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

        public void Clear() => Count = 0;

        public void Add(float lo, float hi)
        {
            if (Count == Lo.Length)
            {
                // A big one was made about as big as it has to be: doubled it would mostly stay empty.
                var room = Count < 1 << 20 ? Count * 2 : Count + Count / 8;
                Array.Resize(ref Lo, room);
                Array.Resize(ref Hi, room);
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
    internal sealed class SpanGrid
    {
        public struct Span
        {
            public float Lo, Hi;
            /// <summary>The highest point of any triangle in it that faces up, and of any that faces down.</summary>
            public float TopUp, TopDown;
            /// <summary>The highest point of any triangle in it that faces up but is no floor to be on.</summary>
            public float TopDead;
            /// <summary>The lowest point of any triangle in it that faces up, and of any that faces down.</summary>
            public float BotUp, BotDown;
            public int Next;
        }

        public readonly int[] Head;
        public readonly SpanPool Pool = new();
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

        /// <summary>Columns in which what is being added is left out (null: none).</summary>
        public Func<int, bool>? Passes;

        /// <summary>The columns anything is added to (null: all).</summary>
        public bool[]? Wanted;

        /// <summary>Empty again, with the room it has.</summary>
        public void Clear()
        {
            Array.Fill(Head, -1);
            (used, spare, Count) = (0, -1, 0);
            if (GroundFloor == null) return;
            Array.Fill(GroundFloor, float.PositiveInfinity);
            Array.Fill(GroundUnder!, float.PositiveInfinity);
        }

        public int Count { get; private set; }
        public long Bytes => Head.Length * 4L + Pool.Room * 32L + (GroundFloor == null ? 0 : Head.Length * 8L);

        /// <param name="dead">The piece faces up but is no floor to be on.</param>
        public void Add(int column, float lo, float hi, AirFacing facing, bool dead, bool ground)
        {
            if (Wanted != null && !Wanted[column] || Passes != null && Passes(column)) return;
            if (ground && GroundFloor != null)
            {
                if (facing == AirFacing.Up) GroundFloor[column] = MathF.Min(GroundFloor[column], lo);
                else if (facing == AirFacing.Down) GroundUnder![column] = MathF.Min(GroundUnder[column], lo);
            }

            float topUp = float.NegativeInfinity, topDown = float.NegativeInfinity, topDead = float.NegativeInfinity, botUp = float.PositiveInfinity, botDown = float.PositiveInfinity;
            if (facing == AirFacing.Up)
            {
                if (dead) topDead = hi;
                else topUp = hi;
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
                if (lo >= span.Lo && hi <= span.Hi)
                {
                    // Inside a span that is already there (the usual case): nothing moves, it only learns what faces where.
                    span.TopUp = MathF.Max(topUp, span.TopUp);
                    span.TopDown = MathF.Max(topDown, span.TopDown);
                    span.TopDead = MathF.Max(topDead, span.TopDead);
                    span.BotUp = MathF.Min(botUp, span.BotUp);
                    span.BotDown = MathF.Min(botDown, span.BotDown);
                    return;
                }
                lo = MathF.Min(lo, span.Lo);
                hi = MathF.Max(hi, span.Hi);
                topUp = MathF.Max(topUp, span.TopUp);
                topDown = MathF.Max(topDown, span.TopDown);
                topDead = MathF.Max(topDead, span.TopDead);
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
                slot = used++;
                Pool.Make(slot);
            }
            Pool[slot] = new Span { Lo = lo, Hi = hi, TopUp = topUp, TopDown = topDown, TopDead = topDead, BotUp = botUp, BotDown = botDown, Next = at };
            if (before < 0) Head[column] = slot;
            else Pool[before].Next = slot;
            Count++;
        }
    }

    /// <summary>
    /// The spans of a grid by number, in blocks: a zone has millions, and one array that doubles as it grows would leave as much again behind
    /// as it holds in the end.
    /// </summary>
    internal sealed class SpanPool
    {
        private const int Bits = 14;
        private SpanGrid.Span[][] blocks = new SpanGrid.Span[64][];
        private int made;

        public ref SpanGrid.Span this[int span] => ref blocks[span >> Bits][span & ((1 << Bits) - 1)];

        public long Room => (long)made << Bits;

        /// <summary>Makes room for a span one further than the last.</summary>
        public void Make(int span)
        {
            if (span >> Bits < made) return;
            if (made == blocks.Length) Array.Resize(ref blocks, made * 2);
            blocks[made++] = new SpanGrid.Span[1 << Bits];
        }
    }

    /// <summary>Cuts triangles along the grid and hands each column the heights of its piece.</summary>
    internal sealed class Raster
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

        /// <summary>What the grid covers, at any height.</summary>
        public Box3 Bounds => new(new Vector3(originX, float.NegativeInfinity, originZ), new Vector3(originX + width * cell, float.PositiveInfinity, originZ + depth * cell));

        /// <summary>False when the triangle lies wholly off the grid.</summary>
        public bool Add(in Vector3 a, in Vector3 b, in Vector3 c, SpanGrid grid, AirFacing facing, bool dead, bool ground)
        {
            float minX = MathF.Min(a.X, MathF.Min(b.X, c.X)), maxX = MathF.Max(a.X, MathF.Max(b.X, c.X));
            float minZ = MathF.Min(a.Z, MathF.Min(b.Z, c.Z)), maxZ = MathF.Max(a.Z, MathF.Max(b.Z, c.Z));
            int x0 = (int)MathF.Floor((minX - originX) * inv), x1 = (int)MathF.Floor((maxX - originX) * inv);
            int z0 = (int)MathF.Floor((minZ - originZ) * inv), z1 = (int)MathF.Floor((maxZ - originZ) * inv);
            if (x1 < 0 || z1 < 0 || x0 >= width || z0 >= depth) return false;
            if (x0 == x1 && z0 == z1)
            {
                grid.Add(z0 * width + x0, MathF.Min(a.Y, MathF.Min(b.Y, c.Y)), MathF.Max(a.Y, MathF.Max(b.Y, c.Y)), facing, dead, ground);
                return true;
            }

            // A triangle that covers many columns covers most of them wholly, and over a column it covers wholly its
            // heights follow from its slope alone: no cutting needed there. Not for triangles near upright, whose
            // slope is too steep to reckon with.
            float normalX = (b.Y - a.Y) * (c.Z - a.Z) - (b.Z - a.Z) * (c.Y - a.Y), normalY = (b.Z - a.Z) * (c.X - a.X) - (b.X - a.X) * (c.Z - a.Z), normalZ = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            var sloped = x1 - x0 >= 3 && z1 - z0 >= 2 && MathF.Abs(normalY) > 0.05f * (MathF.Abs(normalX) + MathF.Abs(normalY) + MathF.Abs(normalZ));
            float slopeX = sloped ? -normalX / normalY : 0, slopeZ = sloped ? -normalZ / normalY : 0;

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
                // The columns of this row the triangle covers wholly: those between where it meets the row's two edges.
                int wholeFrom = 1, wholeTo = 0;
                if (sloped && xTo - xFrom >= 3)
                {
                    float near = originZ + z * cell, far = near + cell, slack = cell * 1e-4f;
                    float nearMin = float.PositiveInfinity, nearMax = float.NegativeInfinity, farMin = float.PositiveInfinity, farMax = float.NegativeInfinity;
                    // The strip, not the row: after the cut at the grid's first column the row's buffer is stale.
                    for (var i = 0; i < rowCount; i++)
                    {
                        if (MathF.Abs(strip[i].Z - near) <= slack)
                        {
                            nearMin = MathF.Min(nearMin, strip[i].X);
                            nearMax = MathF.Max(nearMax, strip[i].X);
                        }
                        if (MathF.Abs(strip[i].Z - far) <= slack)
                        {
                            farMin = MathF.Min(farMin, strip[i].X);
                            farMax = MathF.Max(farMax, strip[i].X);
                        }
                    }
                    if (nearMin <= nearMax && farMin <= farMax)
                    {
                        wholeFrom = Math.Max(xFrom, (int)MathF.Ceiling((MathF.Max(nearMin, farMin) - originX) * inv + 1e-3f));
                        wholeTo = Math.Min(xTo, (int)MathF.Floor((MathF.Min(nearMax, farMax) - originX) * inv - 1e-3f) - 1);
                        if (wholeTo - wholeFrom < 1) wholeTo = wholeFrom - 1;
                    }
                }
                for (var x = xFrom; x <= xTo && rowCount >= 3; x++)
                {
                    if (x == wholeFrom && wholeTo >= wholeFrom)
                    {
                        var rowHeight = a.Y + slopeZ * (originZ + z * cell - a.Z);
                        for (; x <= wholeTo; x++)
                        {
                            float corner = rowHeight + slopeX * (originX + x * cell - a.X), across = corner + slopeX * cell, along = slopeZ * cell;
                            float least = MathF.Min(corner, across), most = MathF.Max(corner, across);
                            grid.Add(z * width + x, along < 0 ? least + along : least, along > 0 ? most + along : most, facing, dead, ground);
                        }
                        // What was covered that way is cut off the strip; the columns after it are cut as usual.
                        Split(strip, rowCount, piece, out _, stripSpare, out rowCount, originX + (wholeTo + 1) * cell, 0);
                        var rest2 = strip;
                        strip = stripSpare;
                        stripSpare = rest2;
                        x = wholeTo;
                        continue;
                    }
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
                    grid.Add(z * width + x, lo, hi, facing, dead, ground);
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
