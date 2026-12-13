using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>
/// The space the game credits a vista in: the event range its Level row names in the zone's layout, a box or an upright
/// cylinder turned by <see cref="Yaw"/> about the vertical. <see cref="Half"/> is the half size on each axis (the layout's
/// scale). The emote counts only from inside it.
/// </summary>
public readonly record struct VistaVolume(Vector3 Centre, Vector3 Half, float Yaw, bool Cylinder)
{
    /// <summary>A Level without a shipped volume: a cylinder of its radius (at least half a yalm), one yalm up and down.</summary>
    public static VistaVolume FromLevel(Vector3 at, float radius) => new(at, new Vector3(MathF.Max(radius, 0.5f), 1f, MathF.Max(radius, 0.5f)), 0, true);

    public Vector3 ToLocal(Vector3 world)
    {
        var o = world - Centre;
        var (s, c) = MathF.SinCos(Yaw);
        return new Vector3(o.X * c - o.Z * s, o.Y, o.X * s + o.Z * c);
    }

    public Vector3 ToWorld(Vector3 local)
    {
        var (s, c) = MathF.SinCos(Yaw);
        return new Vector3(Centre.X + local.X * c + local.Z * s, Centre.Y + local.Y, Centre.Z - local.X * s + local.Z * c);
    }

    private float Narrowest => MathF.Min(Half.X, Half.Z);

    /// <summary>How far inside the side walls the point is, in yalms (negative outside).</summary>
    public float HorizontalMargin(Vector3 world)
    {
        var l = ToLocal(world);
        if (!Cylinder) return MathF.Min(Half.X - MathF.Abs(l.X), Half.Z - MathF.Abs(l.Z));
        var x = l.X / Half.X;
        var z = l.Z / Half.Z;
        return (1f - MathF.Sqrt(x * x + z * z)) * Narrowest;
    }

    public float VerticalMargin(Vector3 world) => Half.Y - MathF.Abs(world.Y - Centre.Y);

    public bool Contains(Vector3 world) => HorizontalMargin(world) >= 0 && VerticalMargin(world) >= 0;

    /// <summary>
    /// Where to stand: the Level point when it lies well inside (it is on the ground the designers chose), else the middle
    /// of the volume at the Level point's height. The game misses emotes near the edge, so "well inside" is a third of
    /// the narrowest half width (at most half a yalm), and never less than the closest the walk can promise to stop.
    /// </summary>
    public Vector3 Stand(Vector3 level)
    {
        var wanted = MathF.Max(MathF.Min(0.5f, Narrowest / 3), 1.5f * NearestStop);
        if (HorizontalMargin(level) >= wanted && VerticalMargin(level) >= 0) return level;
        return Middle(level.Y);
    }

    /// <summary>The middle of the volume at the given height.</summary>
    public Vector3 Middle(float y) => new(Centre.X, y, Centre.Z);

    /// <summary>The closest our precise walk ends to its goal, in yalms.</summary>
    public const float NearestStop = 0.1f;

    /// <summary>How close to <paramref name="stand"/> the walk must stop: inside the volume wherever on that circle it stops.</summary>
    public float WalkRange(Vector3 stand) => Math.Clamp(HorizontalMargin(stand) * 0.6f, NearestStop, 0.6f);
}

/// <summary>The shipped table of vista volumes, keyed by the Adventure row (built offline by NavLab's vistatable).</summary>
public static class VistaVolumes
{
    public static Dictionary<uint, VistaVolume> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var rows = new Dictionary<uint, VistaVolume>();
        foreach (var row in doc.RootElement.GetProperty("volumes").EnumerateArray())
        {
            float F(string name) => row.GetProperty(name).GetSingle();
            rows[row.GetProperty("id").GetUInt32()] = new VistaVolume(new Vector3(F("x"), F("y"), F("z")), new Vector3(F("hx"), F("hy"), F("hz")),
                F("yaw"), row.GetProperty("cylinder").GetBoolean());
        }
        return rows;
    }

    public static string Write(IReadOnlyDictionary<uint, VistaVolume> rows)
    {
        static string N(float f) => f.ToString("0.###", CultureInfo.InvariantCulture);
        var lines = rows.OrderBy(r => r.Key).Select(r =>
            $"    {{\"id\": {r.Key}, \"x\": {N(r.Value.Centre.X)}, \"y\": {N(r.Value.Centre.Y)}, \"z\": {N(r.Value.Centre.Z)}, " +
            $"\"hx\": {N(r.Value.Half.X)}, \"hy\": {N(r.Value.Half.Y)}, \"hz\": {N(r.Value.Half.Z)}, \"yaw\": {N(r.Value.Yaw)}, " +
            $"\"cylinder\": {(r.Value.Cylinder ? "true" : "false")}}}");
        return "{\n  \"volumes\": [\n" + string.Join(",\n", lines) + "\n  ]\n}\n";
    }
}
