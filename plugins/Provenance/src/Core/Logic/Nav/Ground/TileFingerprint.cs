using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>FNV-1a, 64 bits, over the bit patterns of numbers: the same numbers give the same hash on any PC.</summary>
internal struct Fnv
{
    private ulong hash;

    public static Fnv Start() => new() { hash = 14695981039346656037UL };

    public readonly ulong Value => hash;

    public void Add(ulong value)
    {
        for (var shift = 0; shift < 64; shift += 8)
        {
            hash ^= (byte)(value >> shift);
            hash *= 1099511628211UL;
        }
    }

    public void Add(int value) => Add((ulong)(uint)value);

    public void Add(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }
    }

    public void Add(string text)
    {
        Add(text.Length);
        foreach (var c in text) Add((int)c);
    }
    public void Add(float value) => Add((ulong)BitConverter.SingleToUInt32Bits(value));
}

/// <summary>
/// A number for everything a tile is built from: the settings, the tile's place, the version of the builder and of
/// the DotRecast it builds with, and for each placement touching the tile or the border built round it, the content
/// of its mesh, where it stands, its material override and where it comes from. Two tiles with the same fingerprint come out the same, on any PC; a
/// saved tile whose fingerprint no longer matches the zone is stale (a patch moved something), with no version
/// number to bump by hand.
/// </summary>
/// <remarks>
/// The placements are taken in the order of their own hashes rather than their place in the zone's list, so a
/// zone that lists the same things in another order (another load, another reader) gives the same numbers.
/// </remarks>
public static class TileFingerprint
{
    /// <summary>
    /// Raised whenever the builder's output changes for the same input (a new rule for a surface, say). 2: our own
    /// rasterizer on the world's grid, shapes filled from their own surface, only the bottom right under water dropped.
    /// 3: water under ground that faces up (inside the earth) is not swum. 4: a step onto a placed object's top only
    /// within <see cref="GroundSettings.PlacedClimb"/>. 5: only a small placed object's (<see cref="GroundSettings.SmallFootprint"/>),
    /// and water is dropped only under the terrain's own ground. 6: no water or ground is dropped for lying under the
    /// terrain (the terrain holds one-sided bridges and arches with air under them; Western La Noscea). 7: the tile
    /// carries proven jump and drop links, with the collision on both sides of a ledge in its source box.
    /// 8: two cells of wall clearance. Reject saved three-cell maps even for travel estimates outside the zone.
    /// </summary>
    public const int BuilderVersion = 8;

    /// <summary>
    /// The builds of the DotRecast libraries that make and hold the tiles: another release may build differently. Their
    /// informational versions (they name the source commit; the assembly numbers are 1.0.0.0 in every release).
    /// </summary>
    internal static readonly string Library = $"{Informational(typeof(DotRecast.Recast.RcRecast))}/{Informational(typeof(DotRecast.Detour.DtNavMesh))}";

    private static string Informational(Type type)
        => type.Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false) is [System.Reflection.AssemblyInformationalVersionAttribute info, ..]
            ? info.InformationalVersion
            : type.Assembly.GetName().Version?.ToString() ?? "unknown";

    /// <summary>
    /// The fingerprint of a tile of <paramref name="scene"/> as <see cref="GroundTileBuilder"/> would build it, with
    /// the <paramref name="links"/> it carries (see <see cref="GroundLink.CarriedBy"/>).
    /// </summary>
    public static ulong Of(ZoneScene scene, TileCoord tile, GroundSettings settings, IReadOnlyList<GroundLink>? links = null, ZoneFixes? fixes = null)
    {
        var hits = new List<int>();
        var box = GroundTileBuilder.SourceBox(scene, tile, settings);
        scene.InstancesTouching(box, hits);
        fixes ??= ZoneFixes.Empty;
        return Of(scene, hits, tile, settings, fixes.Carried(links, tile, settings), fixes.Touching(box), fixes.Landing(links, tile, settings));
    }

    /// <summary>
    /// The same for a list of placements already found (what touches the tile and its border), the links it carries and
    /// the both-ways links its neighbours carry that land in it (it keeps room for their ways back).
    /// </summary>
    internal static ulong Of(ZoneScene scene, List<int> placements, TileCoord tile, GroundSettings settings, List<GroundLink> carried, NavFix[] geometry,
        IReadOnlyList<GroundLink> landing)
    {
        var each = new ulong[placements.Count];
        for (var i = 0; i < placements.Count; i++) each[i] = Placement(scene.Instances[placements[i]], scene.Meshes[scene.Instances[placements[i]].Mesh]);
        Array.Sort(each);

        var hash = Fnv.Start();
        hash.Add(BuilderVersion);
        hash.Add(Library);
        settings.AddTo(ref hash);
        hash.Add(tile.X);
        hash.Add(tile.Z);
        hash.Add(each.Length);
        foreach (var h in each) hash.Add(h);
        // Links only where a tile carries some: a tile that carries none has the same number whether it was built with a
        // list of links or without one.
        if (carried.Count > 0)
        {
            hash.Add(carried.Count);
            foreach (var link in carried) hash.Add(link.Hash());
        }
        // Only where some land, for the same reason: every other tile keeps the number it had.
        if (landing.Count > 0)
        {
            hash.Add("landing both ways");
            hash.Add(landing.Count);
            foreach (var link in landing) hash.Add(link.Hash());
        }
        if (geometry.Length > 0)
        {
            hash.Add("navigation fixes");
            hash.Add(geometry.Length);
            foreach (var fix in geometry) hash.Add(fix.GeometryHash());
        }
        return hash.Value;
    }

    /// <summary>The hash of one placement: the mesh's content, the transform, the material override and the origin.</summary>
    internal static ulong Placement(in ColliderInstance at, ColliderMesh mesh)
    {
        var hash = Fnv.Start();
        hash.Add(mesh.Hash);
        var m = at.World;
        Span<float> numbers = stackalloc float[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 };
        foreach (var n in numbers) hash.Add(n);
        hash.Add(at.MaterialId);
        hash.Add(at.MaterialMask);
        hash.Add((int)at.Origin);
        return hash.Value;
    }
}
