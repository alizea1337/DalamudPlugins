using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace Provenance.Core.Logic.Nav.Links;

/// <summary>
/// A zone line: walking into its box in <paramref name="Territory"/> takes the character into <paramref name="To"/>, where it stands at
/// <paramref name="Arrival"/>. From the zones' layout files (an ExitRange instance and the PopRange its destination key names).
/// </summary>
/// <param name="At">The middle of the line's box (its trigger volume).</param>
public sealed record ZoneBorder(uint Territory, uint To, Vector3 At, Vector3 Arrival);

/// <summary>
/// The zone lines a player walks across, shipped as <c>borders.json</c> (built offline by <c>navlab borders</c>: the plugin never reads
/// the layout files).
/// </summary>
public sealed class ZoneBorders
{
    public const int Format = 1;

    public IReadOnlyList<ZoneBorder> All { get; }
    private readonly ILookup<uint, ZoneBorder> into;
    private readonly ILookup<uint, ZoneBorder> from;

    public ZoneBorders(IReadOnlyList<ZoneBorder> all)
    {
        All = all;
        into = all.ToLookup(b => b.To);
        from = all.ToLookup(b => b.Territory);
    }

    public static readonly ZoneBorders Empty = new(Array.Empty<ZoneBorder>());

    /// <summary>The lines that lead into a zone.</summary>
    public IEnumerable<ZoneBorder> Into(uint zone) => into[zone];

    /// <summary>The lines that lead out of a zone.</summary>
    public IEnumerable<ZoneBorder> From(uint zone) => from[zone];

    /// <summary>The table without these lines: ones that didn't take this trip's character across (closed until the story opens them, say).</summary>
    public ZoneBorders Without(IReadOnlyCollection<ZoneBorder> shut) => shut.Count == 0 ? this : new(All.Except(shut).ToList());

    /// <summary>The character walked or flew across a line: it came out (a few frames ago at most) where one from the zone it left lands.</summary>
    public bool Crossed(uint left, uint entered, Vector3 at)
        => From(left).Any(b => b.To == entered && Vector2.Distance(new(b.Arrival.X, b.Arrival.Z), new(at.X, at.Z)) <= 10f);

    public static ZoneBorders Read(Stream stream)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(stream); }
        catch (JsonException e) { throw new InvalidDataException("borders.json is not valid JSON: " + e.Message, e); }
        using (doc)
        {
            try
            {
                var root = doc.RootElement;
                var format = root.GetProperty("format").GetInt32();
                if (format != Format) throw new InvalidDataException($"borders.json has format {format}; this build reads {Format}.");
                var all = new List<ZoneBorder>();
                foreach (var b in root.GetProperty("borders").EnumerateArray())
                    all.Add(new ZoneBorder(b.GetProperty("territory").GetUInt32(), b.GetProperty("to").GetUInt32(), V(b.GetProperty("at")), V(b.GetProperty("arrival"))));
                return new ZoneBorders(all);
            }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException)
            {
                throw new InvalidDataException("borders.json doesn't have the expected shape: " + e.Message, e);
            }
        }
    }

    public void Write(Stream stream, string source, string generated)
    {
        using var w = new StreamWriter(stream, new System.Text.UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
        w.Write($"{{\"format\":{Format},\"source\":{JsonSerializer.Serialize(source)},\"generated\":{JsonSerializer.Serialize(generated)},\n\"borders\":[");
        for (var i = 0; i < All.Count; i++)
        {
            var b = All[i];
            w.Write(i == 0 ? "\n" : ",\n");
            w.Write($"{{\"territory\":{b.Territory},\"to\":{b.To},\"at\":{V(b.At)},\"arrival\":{V(b.Arrival)}}}");
        }
        w.Write("\n]}\n");
    }

    private static Vector3 V(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());

    private static string V(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"[{Math.Round(v.X, 2)},{Math.Round(v.Y, 2)},{Math.Round(v.Z, 2)}]");
}

/// <summary>Where a walk across borders may start: a zone the trip reaches itself, from a spot in it (null: unknown), at an extra cost in yalms.</summary>
/// <param name="Extra">What getting there costs on top of the walk, in yalms (a teleport's <see cref="BorderRoutes.TeleportExtra"/>, 0 where the character stands).</param>
public sealed record BorderStart(uint Territory, Vector3? At, float Extra);

/// <summary>The zone lines to cross, in order, from a zone the trip reaches itself (<see cref="Start"/>) into the goal's zone.</summary>
public sealed record BorderRoute(IReadOnlyList<ZoneBorder> Lines)
{
    public uint Start => Lines[0].Territory;

    /// <summary>About how far it is from a spot in <see cref="Start"/> (null: unknown) to where the last line comes out, zone changes included.</summary>
    public float YalmsFrom(Vector3? at)
    {
        var yalms = 0f;
        foreach (var line in Lines)
        {
            yalms += BorderRoutes.Walk(at, line.At) + BorderRoutes.CrossingExtra;
            at = line.Arrival;
        }
        return yalms;
    }
}

/// <summary>
/// The way into a zone no unlocked aetheryte or shard leads to: the cheapest chain of zone lines from a zone the trip can reach, by the
/// straight line in each zone (a teleport and each zone change counted as a stretch of walking).
/// </summary>
public static class BorderRoutes
{
    /// <summary>A teleport (its cast and the loading screen) counted as this many yalms of walking.</summary>
    public const float TeleportExtra = 150f;
    /// <summary>A zone change across a line (its loading screen) counted as this many yalms.</summary>
    public const float CrossingExtra = 40f;
    /// <summary>Where a spot isn't known, the walk across its zone is counted as this long.</summary>
    public const float UnknownWalk = 300f;
    /// <summary>The most zone lines a trip crosses (Steps of Nald into Steps of Thal is one; on into Central Thanalan two).</summary>
    public const int MostBorders = 3;

    public static BorderRoute? Find(ZoneBorders table, uint goal, Vector3? goalAt, IReadOnlyList<BorderStart> starts, int mostBorders = MostBorders)
    {
        // A start in the goal's zone needs no line.
        if (starts.Count == 0 || starts.Any(s => s.Territory == goal)) return null;
        // Layer by layer (the lines crossed so far): the cheapest way to stand in each line's box, and the step it came from.
        var layers = new List<Dictionary<ZoneBorder, (float Cost, ZoneBorder? Before)>>();
        var first = new Dictionary<ZoneBorder, (float Cost, ZoneBorder? Before)>();
        foreach (var s in starts)
            foreach (var line in table.From(s.Territory))
                Improve(first, line, s.Extra + Walk(s.At, line.At), null);
        layers.Add(first);
        while (layers.Count < mostBorders)
        {
            var next = new Dictionary<ZoneBorder, (float Cost, ZoneBorder? Before)>();
            foreach (var (line, reached) in layers[^1])
            {
                if (line.To == goal) continue;
                // Not straight back where it came from.
                foreach (var on in table.From(line.To).Where(n => n.To != line.Territory))
                    Improve(next, on, reached.Cost + CrossingExtra + Walk(line.Arrival, on.At), line);
            }
            if (next.Count == 0) break;
            layers.Add(next);
        }
        var (lowest, depth, last) = (float.MaxValue, -1, (ZoneBorder?)null);
        for (var d = 0; d < layers.Count; d++)
            foreach (var (line, reached) in layers[d])
            {
                if (line.To != goal) continue;
                var cost = reached.Cost + CrossingExtra + Walk(line.Arrival, goalAt);
                if (cost < lowest) (lowest, depth, last) = (cost, d, line);
            }
        if (last == null) return null;
        var lines = new List<ZoneBorder>();
        for (var (at, d) = (last, depth); at != null; d--)
        {
            lines.Insert(0, at);
            at = layers[d][at].Before;
        }
        return new BorderRoute(lines);

        static void Improve(Dictionary<ZoneBorder, (float Cost, ZoneBorder? Before)> layer, ZoneBorder line, float cost, ZoneBorder? before)
        {
            if (!layer.TryGetValue(line, out var known) || cost < known.Cost) layer[line] = (cost, before);
        }
    }

    internal static float Walk(Vector3? from, Vector3? to)
        => from is { } a && to is { } b ? Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z)) : UnknownWalk;
}

/// <summary>How a trip gets into a zone, by the one rule every trip and every "can the run get there" check goes by (<see cref="ZoneReach"/>).</summary>
public enum ReachWay { None, Here, Teleport, Aethernet, Border }

/// <summary>An unlocked teleport destination as the reach rule takes it: its zone and where it stands (null: unknown). Estates count.</summary>
public readonly record struct TeleportPlace(uint Zone, Vector3? At);

/// <summary>A zone with lines out of it that only an attuned shard reaches: the shard's spot and the zone of the city's main aetheryte.</summary>
public readonly record struct ShardPlace(uint Zone, Vector3? At, uint MainZone);

/// <summary>
/// The reach rule: already in the zone; else a teleport to an unlocked destination in it (a public aetheryte or an estate, as Travel's
/// teleport takes either); else, with the aethernet allowed, an attuned shard; else across zone lines (<see cref="BorderRoutes"/>) from the
/// <see cref="Starts"/>. Travel walks by it, and Teleporter's checks and the leve list ask it, so a check never says yes to a place a trip
/// then can't get to.
/// </summary>
public static class ZoneReach
{
    /// <summary>A start only the town's aethernet reaches counts this many yalms more than a teleport (the hop).</summary>
    public const float AethernetHopYalms = 60f;

    /// <summary>
    /// Where a walk across borders may start: every unlocked teleport destination (a teleport's cost), with <paramref name="useAethernet"/>
    /// the zones only an attuned shard reaches, and with <paramref name="fromHere"/> the zone the character stands in, from where it stands
    /// (a trip starting now). Without it (a check whether a place can be got to later, from wherever the run is then) a zone the character
    /// walked into isn't a start: no teleport leads back to it.
    /// </summary>
    public static List<BorderStart> Starts(uint here, Vector3? standing, bool fromHere, IEnumerable<TeleportPlace> teleports, IEnumerable<ShardPlace> shards,
        bool useAethernet)
    {
        var starts = new List<BorderStart>();
        if (fromHere && here != 0) starts.Add(new BorderStart(here, standing, 0f));
        foreach (var t in teleports)
            if (!(fromHere && t.Zone == here)) starts.Add(new BorderStart(t.Zone, t.At, BorderRoutes.TeleportExtra));
        if (!useAethernet) return starts;
        foreach (var s in shards)
            if (!starts.Any(b => b.Territory == s.Zone))
                starts.Add(new BorderStart(s.Zone, s.At, s.MainZone == here ? AethernetHopYalms : BorderRoutes.TeleportExtra + AethernetHopYalms));
        return starts;
    }

    /// <param name="teleportZones">The zones of the unlocked teleport destinations (estates included).</param>
    /// <param name="hasShard">Whether an attuned shard leads into a zone (asked only when the aethernet is allowed and no teleport does).</param>
    /// <param name="starts">The border walk's starts (<see cref="Starts"/>), asked for only when a border walk is weighed.</param>
    /// <param name="borders">Weigh a walk across borders (off for the walk to a line itself, which never plans its own).</param>
    public static (ReachWay Way, BorderRoute? Border) Way(ZoneBorders table, uint zone, Vector3? goal, uint here, IReadOnlyCollection<uint> teleportZones,
        Func<uint, bool> hasShard, bool useAethernet, Func<IReadOnlyList<BorderStart>> starts, bool borders = true)
    {
        if (zone == here) return (ReachWay.Here, null);
        if (teleportZones.Contains(zone)) return (ReachWay.Teleport, null);
        if (useAethernet && hasShard(zone)) return (ReachWay.Aethernet, null);
        if (borders && BorderRoutes.Find(table, zone, goal, starts()) is { } route) return (ReachWay.Border, route);
        return (ReachWay.None, null);
    }
}
