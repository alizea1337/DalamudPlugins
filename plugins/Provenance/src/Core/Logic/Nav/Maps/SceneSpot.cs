using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// What a zone's colliders hold round one spot, in one line for the debug log: how many there are by where they come from, and the
/// ones whose box covers the character standing there (its height and a little below), the biggest first. Written for a house's
/// inside, whose map takes in the collision the game has loaded (the furniture) and can't be rebuilt from the game's files on the
/// test bench: when its map has no ground where the character stands, this says which colliders stand there.
/// </summary>
public static class SceneSpot
{
    /// <summary>At most this many colliders are named.</summary>
    public const int Most = 8;

    /// <summary>The column looked at: from this far below the spot to <see cref="Above"/> over it (yalms).</summary>
    private const float Below = 0.5f, Above = 2.5f;

    public static string Describe(ZoneScene scene, Vector3 at)
    {
        var counts = new int[4];
        var covering = new List<ColliderInstance>();
        foreach (var piece in scene.Instances)
        {
            var origin = (int)piece.Origin;
            if (origin < counts.Length) counts[origin]++;
            var b = piece.Bounds;
            if (b.IsEmpty || at.X < b.Min.X || at.X > b.Max.X || at.Z < b.Min.Z || at.Z > b.Max.Z) continue;
            if (b.Max.Y < at.Y - Below || b.Min.Y > at.Y + Above) continue;
            covering.Add(piece);
        }
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"at {Show(at)}: {scene.Instances.Count} placed colliders ({counts[(int)ColliderOrigin.Terrain]} ground, "
            + $"{counts[(int)ColliderOrigin.Part]} parts, {counts[(int)ColliderOrigin.Invisible]} invisible, {counts[(int)ColliderOrigin.Live]} live); ");
        if (covering.Count == 0) return text.Append("nothing round the spot").ToString();
        text.Append("round the spot: ");
        var named = covering.OrderByDescending(p => Volume(p.Bounds)).Take(Most).ToList();
        text.Append(string.Join("; ", named.Select(p => string.Create(CultureInfo.InvariantCulture,
            $"{Name(p.Origin)} key {p.Key:X} mesh {p.Mesh} ({scene.Meshes[p.Mesh].Indices.Length / 3} triangles) box {Show(p.Bounds.Min)} to {Show(p.Bounds.Max)}, material {p.MaterialId:X}/{p.MaterialMask:X}"))));
        if (covering.Count > named.Count) text.Append(CultureInfo.InvariantCulture, $"; and {covering.Count - named.Count} more");
        return text.ToString();
    }

    private static float Volume(Box3 b) => b.Size.X * b.Size.Y * b.Size.Z;

    private static string Name(ColliderOrigin origin) => origin switch
    {
        ColliderOrigin.Terrain => "ground",
        ColliderOrigin.Part => "part",
        ColliderOrigin.Invisible => "invisible",
        _ => "live",
    };

    private static string Show(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"({v.X:0.0} {v.Y:0.0} {v.Z:0.0})");
}
