using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.Json;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Links;

/// <summary>What a link of the shipped table is, as the player sees it.</summary>
public enum LinkTableKind : byte
{
    /// <summary>A lift (an NPC or a lever) up or down within the zone: Limsa's and Ul'dah's, Kholusia's Rung, the Achora lifts.</summary>
    Lift,
    /// <summary>A boat or ferry across water (some cost gil: the cost is ignored, the trip is taken when it helps).</summary>
    Ferry,
    /// <summary>
    /// A warp into or out of a building of the same zone (the Rogues' Guild, the dock storehouse, a solar). Entering is
    /// taken only when the goal is inside (<see cref="WarpLink.GoalInside"/>); leaving is always allowed.
    /// </summary>
    Interior,
    /// <summary>A portal, a teleporter pad or an NPC who carries one across the zone (Azys Lla, Elpis, Living Memory).</summary>
    Teleporter,
    /// <summary>An elevator of a Cosmic Exploration zone (Oizys), there from a development grade on.</summary>
    Elevator,
    /// <summary>A town's aethernet: from a shard (or the aetheryte) to any other attuned shard of the same zone.</summary>
    Shard,
    /// <summary>A housing district's aethernet: between its plazas, and between its two halves (a loading screen).</summary>
    HousingShard,
    /// <summary>The cosmoliner stops of a Cosmic Exploration zone, each there from a development grade on.</summary>
    Cosmoliner,
}

/// <summary>What is interacted with to take a link.</summary>
public enum LinkTrigger : byte
{
    /// <summary>An NPC (<c>ENpcBase</c> row).</summary>
    Npc,
    /// <summary>An event object (<c>EObj</c> row).</summary>
    Object,
    /// <summary>An aetheryte or aethernet shard (<c>Aetheryte</c> row).</summary>
    Aetheryte,
    /// <summary>A floor trigger in the zone layout. Walking onto it starts the ride.</summary>
    Pad,
}

/// <summary>The thing interacted with: its kind and its row (the object table's base id in game).</summary>
public readonly record struct LinkHolder(LinkTrigger Type, uint Id);

/// <summary>
/// One <c>Warp</c> within a zone: interact with <see cref="Holder"/> at <see cref="From"/>, pick <see cref="Menu"/> when a
/// menu shows (an NPC with several warps), answer Yes only to the question of the <see cref="Warp"/> row (read from the
/// sheet in game, in the client's language; <see cref="Question"/> is the English text, for people), and the
/// character lands at <see cref="To"/>. One way: the way back is its own row.
/// </summary>
/// <param name="Quests">The quests the warp needs (<c>WarpCondition</c>), as <c>Quest</c> rows; empty when none.</param>
/// <param name="Gil">What the game charges: for the chat line, and to leave the link out of a trip that takes no paid link (<see cref="LinkOffer.Usable"/>). The planner doesn't weigh it.</param>
/// <param name="GoalInside">Into a building: taken only when the goal lies inside, never as a shortcut through.</param>
/// <param name="Grade">Cosmic Exploration only: the development grade from which the holder exists; 0 elsewhere.</param>
public sealed record WarpLink(uint Territory, LinkTableKind Kind, uint Warp, LinkHolder Holder, Vector3 From, Vector3 To,
    string Menu, string Question, int Gil, IReadOnlyList<uint> Quests, bool GoalInside, int Grade);

/// <summary>
/// A stop of a <see cref="LinkNetwork"/>: the shard at <see cref="At"/> (what is interacted with) and where one arrives
/// when this stop is picked from another (<see cref="Arrival"/>).
/// </summary>
/// <param name="Row">The stop's row: <c>Aetheryte</c> (town shards: also the one that must be attuned), <c>HousingAethernet</c>, <c>WKSAetheryte</c>.</param>
/// <param name="Place">The <c>PlaceName</c> row the game's menu shows for it.</param>
/// <param name="Grade">Cosmic Exploration only: the development grade from which the stop exists; 0 elsewhere.</param>
/// <param name="Half">Housing districts only: 0 the ward, 1 its subdivision (going between them is a loading screen).</param>
/// <param name="ArrivalOnly">
/// A destination with nothing to interact with (a town's field gate or airship landing): arrived at from the other
/// stops, never left from; its <see cref="At"/> is its arrival.
/// </param>
public sealed record NetworkStop(LinkHolder Trigger, Vector3 At, Vector3 Arrival, uint Row, uint Place, int Grade, int Half, bool ArrivalOnly = false);

/// <summary>A set of stops of one zone where every stop carries one to any other (an aethernet, the cosmoliners).</summary>
public sealed record LinkNetwork(uint Territory, LinkTableKind Kind, IReadOnlyList<NetworkStop> Stops);

/// <summary>
/// The zones' own links from the game's data (<c>links.json</c>, built offline by <c>navlab linktable</c> from the
/// sheets and the zones' layout files, which the plugin doesn't read in game): every warp within a zone, and the
/// aethernets and cosmoliners as networks. Quest-only warp NPCs are left out; duties are left out.
/// </summary>
public sealed record LinkTable(IReadOnlyList<WarpLink> Warps, IReadOnlyList<LinkNetwork> Networks)
{
    /// <summary>The version of the file's layout; a file of another version is refused.</summary>
    public const int Format = 1;

    /// <summary>How the ground map's search names a link of this kind (<see cref="GroundLink.Kind"/>).</summary>
    public static LinkKind GroundKind(LinkTableKind kind) => kind switch
    {
        LinkTableKind.Lift or LinkTableKind.Elevator => LinkKind.Lift,
        LinkTableKind.Shard => LinkKind.Shard,
        LinkTableKind.HousingShard => LinkKind.WardSubdivision,
        LinkTableKind.Cosmoliner => LinkKind.Cosmoliner,
        _ => LinkKind.Transporter,
    };

    /// <summary>Where a town's aetheryte or aethernet shard stands (its <c>Aetheryte</c> row); null for one no town's network has.</summary>
    public Vector3? CrystalPlace(uint aetheryteId)
    {
        foreach (var network in Networks)
            if (network.Kind == LinkTableKind.Shard)
                foreach (var stop in network.Stops)
                    if (stop.Row == aetheryteId && !stop.ArrivalOnly) return stop.At;
        return null;
    }

    /// <summary>Reads a table; <see cref="InvalidDataException"/> for a file of another format or a broken one.</summary>
    public static LinkTable Read(Stream stream)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(stream); }
        catch (JsonException e) { throw new InvalidDataException("links.json is not valid JSON: " + e.Message, e); }
        using (doc)
        {
            try
            {
                var root = doc.RootElement;
                var format = root.GetProperty("format").GetInt32();
                if (format != Format) throw new InvalidDataException($"links.json has format {format}; this build reads {Format}.");
                var warps = new List<WarpLink>();
                foreach (var w in root.GetProperty("warps").EnumerateArray())
                {
                    var quests = new List<uint>();
                    foreach (var q in w.GetProperty("quests").EnumerateArray()) quests.Add(q.GetUInt32());
                    warps.Add(new WarpLink(w.GetProperty("territory").GetUInt32(), Kind(w.GetProperty("kind")), w.GetProperty("warp").GetUInt32(),
                        Holder(w.GetProperty("holder")), V(w.GetProperty("from")), V(w.GetProperty("to")), w.GetProperty("menu").GetString() ?? "",
                        w.GetProperty("question").GetString() ?? "", w.GetProperty("gil").GetInt32(), quests, w.GetProperty("goalInside").GetBoolean(),
                        w.GetProperty("grade").GetInt32()));
                }
                var networks = new List<LinkNetwork>();
                foreach (var n in root.GetProperty("networks").EnumerateArray())
                {
                    var stops = new List<NetworkStop>();
                    foreach (var s in n.GetProperty("stops").EnumerateArray())
                        stops.Add(new NetworkStop(Holder(s.GetProperty("trigger")), V(s.GetProperty("at")), V(s.GetProperty("arrival")), s.GetProperty("row").GetUInt32(),
                            s.GetProperty("place").GetUInt32(), s.GetProperty("grade").GetInt32(), s.GetProperty("half").GetInt32(), s.GetProperty("arrivalOnly").GetBoolean()));
                    networks.Add(new LinkNetwork(n.GetProperty("territory").GetUInt32(), Kind(n.GetProperty("kind")), stops));
                }
                return new LinkTable(warps, networks);
            }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException)
            {
                throw new InvalidDataException("links.json is broken: " + e.Message, e);
            }
        }
    }

    /// <summary>Writes the table, one link or stop a line (positions to a hundredth of a yalm), so a change reads as a small diff.</summary>
    public void Write(Stream stream, string source, string generated)
    {
        using var w = new StreamWriter(stream, new System.Text.UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
        w.Write($"{{\"format\":{Format},\"source\":{Json(source)},\"generated\":{Json(generated)},\n\"warps\":[");
        for (var i = 0; i < Warps.Count; i++)
        {
            var l = Warps[i];
            w.Write(i == 0 ? "\n" : ",\n");
            w.Write($"{{\"territory\":{l.Territory},\"kind\":{Json(Name(l.Kind))},\"warp\":{l.Warp},\"holder\":{Holder(l.Holder)},\"from\":{V(l.From)},\"to\":{V(l.To)},"
                + $"\"menu\":{Json(l.Menu)},\"question\":{Json(l.Question)},\"gil\":{l.Gil},\"quests\":[{string.Join(',', l.Quests)}],"
                + $"\"goalInside\":{(l.GoalInside ? "true" : "false")},\"grade\":{l.Grade}}}");
        }
        w.Write("\n],\n\"networks\":[");
        for (var i = 0; i < Networks.Count; i++)
        {
            var n = Networks[i];
            w.Write(i == 0 ? "\n" : ",\n");
            w.Write($"{{\"territory\":{n.Territory},\"kind\":{Json(Name(n.Kind))},\"stops\":[");
            for (var j = 0; j < n.Stops.Count; j++)
            {
                var s = n.Stops[j];
                w.Write(j == 0 ? "\n  " : ",\n  ");
                w.Write($"{{\"trigger\":{Holder(s.Trigger)},\"at\":{V(s.At)},\"arrival\":{V(s.Arrival)},\"row\":{s.Row},\"place\":{s.Place},\"grade\":{s.Grade},\"half\":{s.Half},\"arrivalOnly\":{(s.ArrivalOnly ? "true" : "false")}}}");
            }
            w.Write("]}");
        }
        w.Write("\n]}\n");
    }

    /// <summary>The kind's name in the file (lowercase, a dash between words).</summary>
    public static string Name(LinkTableKind kind) => kind switch
    {
        LinkTableKind.HousingShard => "housing-shard",
        _ => kind.ToString().ToLowerInvariant(),
    };

    private static LinkTableKind Kind(JsonElement e)
    {
        var text = e.GetString();
        foreach (var kind in Enum.GetValues<LinkTableKind>())
            if (Name(kind) == text) return kind;
        throw new InvalidDataException($"links.json names an unknown kind \"{text}\".");
    }

    private static LinkHolder Holder(JsonElement e)
    {
        var type = e.GetProperty("type").GetString() switch
        {
            "enpc" => LinkTrigger.Npc,
            "eobj" => LinkTrigger.Object,
            "aetheryte" => LinkTrigger.Aetheryte,
            var other => throw new InvalidDataException($"links.json names an unknown trigger \"{other}\"."),
        };
        return new LinkHolder(type, e.GetProperty("id").GetUInt32());
    }

    private static string Holder(LinkHolder h)
        => $"{{\"type\":\"{h.Type switch { LinkTrigger.Npc => "enpc", LinkTrigger.Object => "eobj", _ => "aetheryte" }}\",\"id\":{h.Id}}}";

    private static Vector3 V(JsonElement a) => new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());

    private static string V(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"[{R(v.X)},{R(v.Y)},{R(v.Z)}]");

    private static string R(float f) => MathF.Round(f, 2).ToString("0.##", CultureInfo.InvariantCulture);

    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Json(string text) => JsonSerializer.Serialize(text, Plain);
}
