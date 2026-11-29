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
    public void Add(float value) => Add((ulong)BitConverter.SingleToUInt32Bits(value));
}

/// <summary>
/// A number for everything a tile is built from: the settings, the tile's place, the version of the builder, and
/// for each placement touching the tile or the border built round it, the content of its mesh, where it stands, its
/// material override and where it comes from. Two tiles with the same fingerprint come out the same, on any PC; a
/// saved tile whose fingerprint no longer matches the zone is stale (a patch moved something), with no version
/// number to bump by hand.
/// </summary>
/// <remarks>
/// The placements are taken in the order of their own hashes rather than their place in the zone's list, so a
/// zone that lists the same things in another order (another load, another reader) gives the same numbers.
/// </remarks>
public static class TileFingerprint
{
    /// <summary>Raised whenever the builder's output changes for the same input (a new rule for a surface, say).</summary>
    public const int BuilderVersion = 1;

    /// <summary>The fingerprint of a tile of <paramref name="scene"/> as <see cref="GroundTileBuilder"/> would build it.</summary>
    public static ulong Of(ZoneScene scene, TileCoord tile, GroundSettings settings)
    {
        var hits = new List<int>();
        scene.InstancesTouching(GroundTileBuilder.SourceBox(scene, tile, settings), hits);
        return Of(scene, hits, tile, settings);
    }

    /// <summary>The same for a list of placements already found (what touches the tile and its border).</summary>
    internal static ulong Of(ZoneScene scene, List<int> placements, TileCoord tile, GroundSettings settings)
    {
        var each = new ulong[placements.Count];
        for (var i = 0; i < placements.Count; i++) each[i] = Of(scene.Instances[placements[i]], scene.Meshes[scene.Instances[placements[i]].Mesh]);
        Array.Sort(each);

        var hash = Fnv.Start();
        hash.Add(BuilderVersion);
        settings.AddTo(ref hash);
        hash.Add(tile.X);
        hash.Add(tile.Z);
        hash.Add(each.Length);
        foreach (var h in each) hash.Add(h);
        return hash.Value;
    }

    /// <summary>The hash of one placement: the mesh's content, the transform, the material override and the origin.</summary>
    private static ulong Of(in ColliderInstance at, ColliderMesh mesh)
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
