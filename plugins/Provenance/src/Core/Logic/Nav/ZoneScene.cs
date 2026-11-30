using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav;

/// <summary>A box along the axes (Y is up, one unit is a yalm).</summary>
public readonly record struct Box3(Vector3 Min, Vector3 Max)
{
    /// <summary>Holds nothing; grows to whatever is added to it.</summary>
    public static Box3 Empty => new(new Vector3(float.PositiveInfinity), new Vector3(float.NegativeInfinity));

    public bool IsEmpty => Min.X > Max.X || Min.Y > Max.Y || Min.Z > Max.Z;
    public Vector3 Size => IsEmpty ? Vector3.Zero : Max - Min;
    public Vector3 Centre => (Min + Max) * 0.5f;

    public Box3 With(Vector3 point) => new(Vector3.Min(Min, point), Vector3.Max(Max, point));
    public Box3 With(in Box3 other) => other.IsEmpty ? this : new(Vector3.Min(Min, other.Min), Vector3.Max(Max, other.Max));
    public Box3 Grown(float by) => IsEmpty ? this : new(Min - new Vector3(by), Max + new Vector3(by));

    public bool Touches(in Box3 other)
        => Min.X <= other.Max.X && Max.X >= other.Min.X
        && Min.Y <= other.Max.Y && Max.Y >= other.Min.Y
        && Min.Z <= other.Max.Z && Max.Z >= other.Min.Z;

    public bool Holds(Vector3 point)
        => point.X >= Min.X && point.X <= Max.X && point.Y >= Min.Y && point.Y <= Max.Y && point.Z >= Min.Z && point.Z <= Max.Z;

    public bool IntersectsSegment(Vector3 from, Vector3 to)
    {
        var delta = to - from;
        float enter = 0, leave = 1;
        return Clip(from.X, delta.X, Min.X, Max.X, ref enter, ref leave)
            && Clip(from.Z, delta.Z, Min.Z, Max.Z, ref enter, ref leave)
            && Clip(from.Y, delta.Y, Min.Y, Max.Y, ref enter, ref leave);
    }

    private static bool Clip(float start, float delta, float low, float high, ref float enter, ref float leave)
    {
        if (MathF.Abs(delta) < 0.0001f) return start >= low && start <= high;
        var a = (low - start) / delta;
        var b = (high - start) / delta;
        enter = MathF.Max(enter, MathF.Min(a, b));
        leave = MathF.Min(leave, MathF.Max(a, b));
        return enter <= leave;
    }

    /// <summary>The box round a set of points once each is moved by <paramref name="world"/>.</summary>
    public static Box3 Of(ReadOnlySpan<Vector3> points, in Matrix4x4 world)
    {
        var box = Empty;
        foreach (var p in points) box = box.With(Vector3.Transform(p, world));
        return box;
    }
}

/// <summary>
/// One collision shape as the game's files hold it, in its own space: triangles with the game's 64-bit material on
/// each. Shared by every place the zone puts it (a rock used two hundred times is one mesh).
/// </summary>
public sealed class ColliderMesh
{
    public ColliderMesh(Vector3[] vertices, int[] indices, ulong[] materials, ulong hash)
    {
        if (indices.Length != materials.Length * 3) throw new ArgumentException("Three indices and one material per triangle.");
        Vertices = vertices;
        Indices = indices;
        Materials = materials;
        Hash = hash;
        var box = Box3.Empty;
        foreach (var v in vertices) box = box.With(v);
        Bounds = box;
    }

    public Vector3[] Vertices { get; }
    /// <summary>Three per triangle, into <see cref="Vertices"/>.</summary>
    public int[] Indices { get; }
    /// <summary>One per triangle: the material as the file has it (see <see cref="ColliderInstance.Material"/>).</summary>
    public ulong[] Materials { get; }
    public Box3 Bounds { get; }
    /// <summary>Of the content: the same triangles give the same number, on any PC and after any patch.</summary>
    public ulong Hash { get; }
    public int TriangleCount => Materials.Length;
}

/// <summary>Where a collider comes from (for statistics and for the rules that differ by kind).</summary>
public enum ColliderOrigin : byte
{
    /// <summary>The ground itself.</summary>
    Terrain,
    /// <summary>A visible object with collision (a rock, a house, a fence).</summary>
    Part,
    /// <summary>An invisible collider (a wall round an area, a blocker).</summary>
    Invisible,
    /// <summary>Taken from what the game has loaded right now (placed furniture).</summary>
    Live,
}

/// <summary>One place a mesh stands in the zone.</summary>
/// <param name="Mesh">Index into <see cref="ZoneScene.Meshes"/>.</param>
/// <param name="World">From the mesh's own space to the zone's.</param>
/// <param name="Bounds">Round the placed mesh, in the zone's space.</param>
/// <param name="Key">The game's own id of this placement where it has one, else 0 (fix tables name colliders by it).</param>
/// <param name="MaterialId">The placement's own material bits.</param>
/// <param name="MaterialMask">Which bits of a triangle's material the placement overrides with <paramref name="MaterialId"/>.</param>
public readonly record struct ColliderInstance(int Mesh, Matrix4x4 World, Box3 Bounds, ulong Key, ulong MaterialId, ulong MaterialMask, ColliderOrigin Origin)
{
    /// <summary>
    /// The material a triangle of the mesh has at this placement, by the game's own rule: with no mask the triangle
    /// keeps its own; otherwise the masked bits are cleared and the whole of the placement's material is laid over
    /// (also its bits outside the mask). A simple shape has no triangle materials, so its placement is given a full
    /// mask and the result is the placement's material alone.
    /// </summary>
    public ulong Material(ulong triangle) => MaterialMask == 0 ? triangle : (triangle & ~MaterialMask) | MaterialId;

    /// <summary>
    /// The placement turns the mesh inside out (it is mirrored): its triangles then run the other way round, and
    /// <see cref="ZoneScene.Triangles(int, TriangleSink)"/> swaps two corners so that they still face outwards.
    /// </summary>
    public bool Mirrored => World.GetDeterminant() < 0;
}

/// <summary>Takes one triangle in the zone's space with its material at that place.</summary>
public delegate void TriangleSink(in Vector3 a, in Vector3 b, in Vector3 c, ulong material);

/// <summary>
/// Everything solid in a zone: the meshes and where each stands. The one input of the ground map and the flight map,
/// whether it was read in game (the zone's object list from memory, the triangles from the collision files) or by
/// the test bench from the files alone. Never changes once built.
/// </summary>
public sealed class ZoneScene
{
    /// <summary>Side of a cell of the lookup grid (X and Z), in yalms.</summary>
    private const float Cell = 64f;

    /// <summary>
    /// How far from the zone's origin anything counts, in yalms, along every axis. Zones reach a few thousand yalms;
    /// a placement or triangle beyond this (or with a coordinate that is not a number) is damaged data, and taking
    /// it in would make the zone's bounds, its lookup grid and the ground map's list of tiles endless.
    /// </summary>
    public const float WorldLimit = 16384f;

    /// <summary>Whether a triangle lies within <see cref="WorldLimit"/> with every coordinate a number.</summary>
    public static bool Sane(in Vector3 a, in Vector3 b, in Vector3 c) => Sane(a) && Sane(b) && Sane(c);

    private static bool Sane(in Vector3 v)
        => MathF.Abs(v.X) <= WorldLimit && MathF.Abs(v.Y) <= WorldLimit && MathF.Abs(v.Z) <= WorldLimit; // false for NaN too

    private readonly Dictionary<(int X, int Z), List<int>> grid = new();

    private ZoneScene(List<ColliderMesh> meshes, List<ColliderInstance> instances)
    {
        Meshes = meshes;
        Instances = instances;
        var box = Box3.Empty;
        long triangles = 0;
        for (var i = 0; i < instances.Count; i++)
        {
            var at = instances[i];
            if (at.Bounds.IsEmpty || !float.IsFinite(at.Bounds.Min.X + at.Bounds.Min.Y + at.Bounds.Min.Z + at.Bounds.Max.X + at.Bounds.Max.Y + at.Bounds.Max.Z)) continue;
            box = box.With(Limited(at.Bounds));
            triangles += meshes[at.Mesh].TriangleCount;
            var (x0, z0, x1, z1) = Cells(at.Bounds);
            for (var x = x0; x <= x1; x++)
                for (var z = z0; z <= z1; z++)
                {
                    if (!grid.TryGetValue((x, z), out var list)) grid[(x, z)] = list = new List<int>();
                    list.Add(i);
                }
        }
        Bounds = box;
        TriangleCount = triangles;
    }

    public IReadOnlyList<ColliderMesh> Meshes { get; }
    public IReadOnlyList<ColliderInstance> Instances { get; }

    /// <summary>Adds visit-local placements, sharing the original meshes and their transformed bounds.</summary>
    internal ZoneScene WithPlacements(ZoneScene additions)
    {
        if (additions.Instances.Count == 0) return this;
        var meshes = new List<ColliderMesh>(Meshes);
        meshes.AddRange(additions.Meshes);
        var placements = new List<ColliderInstance>(Instances);
        foreach (var piece in additions.Instances)
            placements.Add(piece with { Mesh = piece.Mesh + Meshes.Count });
        return new ZoneScene(meshes, placements);
    }
    /// <summary>Round everything in the zone.</summary>
    public Box3 Bounds { get; }
    /// <summary>Counted per placement (a mesh placed twice counts twice).</summary>
    public long TriangleCount { get; }

    private static (int X0, int Z0, int X1, int Z1) Cells(in Box3 box)
    {
        var limited = Limited(box);
        return ((int)MathF.Floor(limited.Min.X / Cell), (int)MathF.Floor(limited.Min.Z / Cell), (int)MathF.Floor(limited.Max.X / Cell), (int)MathF.Floor(limited.Max.Z / Cell));
    }

    /// <summary>A box cut down to <see cref="WorldLimit"/>.</summary>
    private static Box3 Limited(in Box3 box)
        => new(Vector3.Clamp(box.Min, new Vector3(-WorldLimit), new Vector3(WorldLimit)), Vector3.Clamp(box.Max, new Vector3(-WorldLimit), new Vector3(WorldLimit)));

    /// <summary>The placements whose bounds touch the box, each once, in rising order (the same order every time).</summary>
    public void InstancesTouching(in Box3 box, List<int> into)
    {
        into.Clear();
        if (box.IsEmpty || Bounds.IsEmpty || !box.Touches(Bounds)) return;
        var clipped = new Box3(Vector3.Max(box.Min, Bounds.Min), Vector3.Min(box.Max, Bounds.Max));
        var (x0, z0, x1, z1) = Cells(clipped);
        var seen = new HashSet<int>();
        for (var x = x0; x <= x1; x++)
            for (var z = z0; z <= z1; z++)
            {
                if (!grid.TryGetValue((x, z), out var list)) continue;
                foreach (var i in list)
                    if (Instances[i].Bounds.Touches(box) && seen.Add(i)) into.Add(i);
            }
        into.Sort();
    }

    /// <summary>
    /// Every triangle of every placement whose bounds touch the box, in the zone's space. A triangle may lie outside
    /// the box (its placement only has to touch it); the caller clips where that matters.
    /// </summary>
    public void Triangles(in Box3 box, TriangleSink sink)
    {
        var hits = new List<int>();
        InstancesTouching(box, hits);
        foreach (var i in hits) Triangles(i, sink);
    }

    /// <summary>
    /// Every triangle of one placement, in the zone's space. A triangle faces the side from which its corners run
    /// counter-clockwise (the game's files and <see cref="UnitShapes"/> are made that way), also where the placement
    /// mirrors its mesh.
    /// </summary>
    public void Triangles(int instance, TriangleSink sink)
    {
        var at = Instances[instance];
        var mesh = Meshes[at.Mesh];
        var world = at.World;
        var mirrored = at.Mirrored;
        var v = mesh.Vertices;
        var ix = mesh.Indices;
        for (var t = 0; t < mesh.Materials.Length; t++)
        {
            var a = Vector3.Transform(v[ix[t * 3]], world);
            var b = Vector3.Transform(v[ix[t * 3 + 1]], world);
            var c = Vector3.Transform(v[ix[t * 3 + 2]], world);
            var material = at.Material(mesh.Materials[t]);
            if (mirrored) sink(in a, in c, in b, material);
            else sink(in a, in b, in c, material);
        }
    }

    /// <summary>Whether the segment goes through the triangle (from either side), and where.</summary>
    public static bool Crosses(in Vector3 p, in Vector3 q, in Vector3 a, in Vector3 b, in Vector3 c, out Vector3 at)
    {
        at = default;
        Vector3 e1 = b - a, e2 = c - a, d = q - p;
        var h = Vector3.Cross(d, e2);
        var det = Vector3.Dot(e1, h);
        if (MathF.Abs(det) < 1e-12f) return false; // along the triangle's own plane
        var inv = 1f / det;
        var s = p - a;
        var u = Vector3.Dot(s, h) * inv;
        if (u < 0 || u > 1) return false;
        var k = Vector3.Cross(s, e1);
        var v = Vector3.Dot(d, k) * inv;
        if (v < 0 || u + v > 1) return false;
        var t = Vector3.Dot(e2, k) * inv;
        if (t < 0 || t > 1) return false;
        at = p + d * t;
        return true;
    }

    /// <summary>Puts a scene together: by the zone readers, and by tests that need a small world of their own.</summary>
    public sealed class Builder
    {
        private readonly List<ColliderMesh> meshes = new();
        private readonly List<ColliderInstance> instances = new();

        /// <summary>Adds a mesh; the number it returns is what placements name it by.</summary>
        public int Mesh(ColliderMesh mesh)
        {
            meshes.Add(mesh);
            return meshes.Count - 1;
        }

        public int Mesh(Vector3[] vertices, int[] indices, ulong material = 0)
        {
            var materials = new ulong[indices.Length / 3];
            Array.Fill(materials, material);
            return Mesh(new ColliderMesh(vertices, indices, materials, ContentHash(vertices, indices, materials)));
        }

        public Builder Place(int mesh, in Matrix4x4 world, ulong key = 0, ulong materialId = 0, ulong materialMask = 0, ColliderOrigin origin = ColliderOrigin.Part)
        {
            instances.Add(new ColliderInstance(mesh, world, Box3.Of(meshes[mesh].Vertices, world), key, materialId, materialMask, origin));
            return this;
        }

        /// <summary>A flat rectangle at one height, facing up (a floor).</summary>
        public Builder Floor(float minX, float minZ, float maxX, float maxZ, float y, ulong material = 0)
        {
            var mesh = Mesh(
                new[] { new Vector3(minX, y, minZ), new Vector3(maxX, y, minZ), new Vector3(maxX, y, maxZ), new Vector3(minX, y, maxZ) },
                new[] { 0, 2, 1, 0, 3, 2 }, material);
            return Place(mesh, Matrix4x4.Identity, origin: ColliderOrigin.Terrain);
        }

        /// <summary>A closed box (twelve triangles, facing out).</summary>
        public Builder Block(Vector3 min, Vector3 max, ulong material = 0)
        {
            var v = new[]
            {
                new Vector3(min.X, min.Y, min.Z), new Vector3(max.X, min.Y, min.Z), new Vector3(max.X, min.Y, max.Z), new Vector3(min.X, min.Y, max.Z),
                new Vector3(min.X, max.Y, min.Z), new Vector3(max.X, max.Y, min.Z), new Vector3(max.X, max.Y, max.Z), new Vector3(min.X, max.Y, max.Z),
            };
            var i = new[]
            {
                0, 1, 2, 0, 2, 3, // bottom
                4, 6, 5, 4, 7, 6, // top
                0, 4, 5, 0, 5, 1, // -Z
                1, 5, 6, 1, 6, 2, // +X
                2, 6, 7, 2, 7, 3, // +Z
                3, 7, 4, 3, 4, 0, // -X
            };
            return Place(Mesh(v, i, material), Matrix4x4.Identity);
        }

        public ZoneScene Build() => new(meshes, instances);
    }

    /// <summary>FNV-1a over a mesh's numbers: the same content gives the same hash everywhere.</summary>
    public static ulong ContentHash(ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> indices, ReadOnlySpan<ulong> materials)
    {
        var hash = 14695981039346656037UL;
        foreach (var v in vertices)
        {
            hash = Mix(hash, BitConverter.SingleToUInt32Bits(v.X));
            hash = Mix(hash, BitConverter.SingleToUInt32Bits(v.Y));
            hash = Mix(hash, BitConverter.SingleToUInt32Bits(v.Z));
        }
        foreach (var i in indices) hash = Mix(hash, (uint)i);
        foreach (var m in materials)
        {
            hash = Mix(hash, (uint)m);
            hash = Mix(hash, (uint)(m >> 32));
        }
        return hash;
    }

    private static ulong Mix(ulong hash, uint value)
    {
        for (var shift = 0; shift < 32; shift += 8)
        {
            hash ^= (byte)(value >> shift);
            hash *= 1099511628211UL;
        }
        return hash;
    }
}
