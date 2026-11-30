using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav.Links;

namespace NavLab;

/// <summary>
/// Builds the table of the zones' own links (<see cref="LinkTable"/>, shipped as <c>links.json</c>) from the game's
/// sheets and the zones' layout files:
/// <list type="bullet">
/// <item>every <c>Warp</c> whose holder (an NPC's <c>ENpcData</c> or an event object's <c>Data</c>, directly or
/// through a greeting, a topic menu or an event array) stands in a zone and lands in the same zone; the landing is the
/// layout's PopRange whose key is <c>Warp.PopRange</c> (the Level sheet only where the layout has none);</item>
/// <item>Oizys's elevators (<c>WKSWarp</c>: event object, warp, development grade);</item>
/// <item>each town's aethernet within a zone (<c>Aetheryte</c> rows of one <c>AethernetGroup</c>: the shard placed in
/// the layout, the arrival at the PopRange of <c>Aetheryte.Level[0]</c>; members with no shard are arrival only);</item>
/// <item>each housing district's aethernet (<c>HousingAethernet</c>: the shard is the event object whose <c>Data</c> is
/// the row, the arrival its <c>Level</c> PopRange, the half from the name);</item>
/// <item>the cosmoliner stops of each Cosmic Exploration zone (<c>WKSAetheryte</c>, <c>WKSAetheryteObjectGroup</c>: the
/// stop's event object and the grade it exists from; no sheet names an arrival, so it is the stop itself).</item>
/// </list>
/// Left out: duties (only the zones a player walks in, <see cref="Bench.WalkableUses"/>), festival layers, and NPCs
/// that exist only during a quest ("Return to the goodly adventurer?": a warp that needs a quest, back to a person).
/// </summary>
public static class LinkTableBuilder
{
    /// <summary>What was built and what was left out, for the command's account.</summary>
    public sealed class Account
    {
        public int Territories, QuestOnly, NoLanding, Duplicates;
        public readonly List<string> Notes = new();
    }

    /// <summary>Warps whose question says "Enter" but which lead out of a building: the Lochs' "Enter the tunnel?" out of the Ala Mhigan Quarter.</summary>
    private static readonly HashSet<uint> OutOfABuilding = new() { 131257 };

    // An NPC who exists only during a quest says where it takes one back to, by a person ("the goodly adventurer").
    private static readonly Regex QuestOnlyReturn = new("^Return to the [a-z]", RegexOptions.CultureInvariant);

    public static LinkTable Build(Bench bench, IEnumerable<uint> territories, Account account)
    {
        var game = bench.Game;
        var warps = game.GetExcelSheet<Warp>()!;
        var conditions = game.GetExcelSheet<WarpCondition>()!;
        var levels = game.GetExcelSheet<Level>()!;
        var places = game.GetExcelSheet<PlaceName>()!;
        var holders = Holders(bench);
        var elevators = game.GetExcelSheet<WKSWarp>()!.Where(r => r.Unknown0 != 0).ToDictionary(r => r.Unknown0, r => (Warp: r.Unknown1, Grade: (int)r.Unknown2));
        var prefabs = new Dictionary<string, List<LayoutLayer>?>(StringComparer.Ordinal);

        var warpLinks = new List<WarpLink>();
        var networks = new List<LinkNetwork>();
        foreach (var territory in territories)
        {
            account.Territories++;
            var markers = ZoneMarkers.Load(game, territory, prefabs).All;
            // Where warps land: the PopRanges by key, the zone's own (not nested) first.
            var pops = new Dictionary<uint, Vector3>();
            foreach (var m in markers.Where(m => m.Type == LayoutReader.PopRange).OrderBy(m => m.Nested))
                pops.TryAdd(m.Key, m.At);
            Vector3? Landing(uint pop)
            {
                if (pops.TryGetValue(pop, out var at)) return at;
                return levels.GetRowOrDefault(pop) is { } l && l.Territory.RowId == territory ? new Vector3(l.X, l.Y, l.Z) : null;
            }

            // Warps.
            var seen = new HashSet<(uint, uint, int, int, int)>();
            foreach (var m in markers)
            {
                if (m.Type is not (LayoutReader.EventNpc or LayoutReader.EventObject) || !m.Shown && !Cosmic(bench, territory)) continue;
                var npc = m.Type == LayoutReader.EventNpc;
                var held = new List<(uint Warp, int Grade, bool Elevator)>();
                if ((npc ? holders.Npcs : holders.Objects).TryGetValue(m.BaseId, out var list)) held.AddRange(list.Select(w => (w, 0, false)));
                if (!npc && elevators.TryGetValue(m.BaseId, out var lift)) held.Add((lift.Warp, lift.Grade, true));
                foreach (var (w, grade, elevator) in held)
                {
                    if (warps.GetRowOrDefault(w) is not { } warp || warp.TerritoryType.RowId != territory) continue;
                    var question = warp.Question.ExtractText();
                    var condition = conditions.GetRowOrDefault(warp.WarpCondition.RowId);
                    var quests = condition is { } c
                        ? new[] { c.RequiredQuest1.RowId, c.RequiredQuest2.RowId, c.RequiredQuest3.RowId, c.RequiredQuest4.RowId }.Where(q => q != 0).ToArray()
                        : Array.Empty<uint>();
                    // Holders on a quest's layer ("QST_...") are kept: most stay once the quest is done (Elpis's portals,
                    // Living Memory's gates); whether one is there is the game's to say (the object table, in game).
                    if (npc && quests.Length > 0 && QuestOnlyReturn.IsMatch(question))
                    {
                        account.QuestOnly++;
                        account.Notes.Add($"{territory}: quest-only, left out: warp {w} \"{question}\" of {(npc ? "NPC" : "object")} {m.BaseId} (layer {m.Layer})");
                        continue;
                    }
                    if (Landing(warp.PopRange.RowId) is not { } to)
                    {
                        account.NoLanding++;
                        account.Notes.Add($"{territory}: warp {w} \"{question}\" of {(npc ? "NPC" : "object")} {m.BaseId}: no landing {warp.PopRange.RowId} in the zone");
                        continue;
                    }
                    if (!seen.Add((w, m.BaseId, (int)MathF.Round(m.At.X), (int)MathF.Round(m.At.Y), (int)MathF.Round(m.At.Z))))
                    {
                        account.Duplicates++;
                        continue;
                    }
                    var kind = elevator ? LinkTableKind.Elevator : Classify(question, condition?.Gil ?? 0);
                    warpLinks.Add(new WarpLink(territory, kind, w, new LinkHolder(npc ? LinkTrigger.Npc : LinkTrigger.Object, m.BaseId), m.At, to,
                        warp.Name.ExtractText(), question, condition?.Gil ?? 0, quests,
                        GoalInside: kind == LinkTableKind.Interior && question.StartsWith("Enter ", StringComparison.Ordinal) && !OutOfABuilding.Contains(w), grade));
                }
            }

            if (Town(bench, territory, markers, Landing) is { } town) networks.AddRange(town);
            if (Housing(bench, territory, markers, Landing, places) is { } housing) networks.Add(housing);
            if (Cosmoliners(bench, territory, markers) is { } cosmic) networks.Add(cosmic);
        }
        warpLinks.Sort((a, b) => a.Territory != b.Territory ? a.Territory.CompareTo(b.Territory) : a.Warp != b.Warp ? a.Warp.CompareTo(b.Warp) : a.Holder.Id.CompareTo(b.Holder.Id));
        networks.Sort((a, b) => a.Territory != b.Territory ? a.Territory.CompareTo(b.Territory) : a.Kind.CompareTo(b.Kind));
        return new LinkTable(warpLinks, networks);
    }

    /// <summary>The zones the table covers: every territory a player walks in (no duties), with a background.</summary>
    public static List<uint> Walkable(Bench bench)
        => bench.Game.GetExcelSheet<TerritoryType>()!
            .Where(t => Bench.WalkableUses.ContainsKey(t.TerritoryIntendedUse.RowId) && t.Bg.ExtractText().Length > 0)
            .Select(t => t.RowId).ToList();

    private static bool Cosmic(Bench bench, uint territory)
        => bench.Game.GetExcelSheet<TerritoryType>()!.GetRowOrDefault(territory)?.TerritoryIntendedUse.RowId == 60;

    /// <summary>
    /// A warp's kind from its own words and price (the sheets name no kind): a price makes a ferry; "Enter", "Leave",
    /// "Exit" a building; lifts and their likes by the words their questions use; the rest teleporters.
    /// </summary>
    public static LinkTableKind Classify(string question, int gil)
    {
        if (gil > 0 || question.StartsWith("Board ", StringComparison.Ordinal) || question.Contains("ferry", StringComparison.Ordinal)
            || Regex.IsMatch(question, "^Travel to (the Minotaur Malm|Nald's Reflection|Aleport)", RegexOptions.CultureInvariant)
            || question.StartsWith("Return to Costa del Sol", StringComparison.Ordinal))
            return LinkTableKind.Ferry;
        if (Regex.IsMatch(question, "^(Enter|Leave|Exit) ", RegexOptions.CultureInvariant) && !question.Contains("landing", StringComparison.Ordinal))
            return LinkTableKind.Interior;
        if (Regex.IsMatch(question, "lift|airship landing|Ascend|Descend|Rung\\?|Canopy|Buttress|Drowning Wench|Ruby Road Exchange|station|floor|upward|skyward|downward|Circuit|lower levels|main level|roof",
                RegexOptions.CultureInvariant))
            return LinkTableKind.Lift;
        return LinkTableKind.Teleporter;
    }

    private sealed record HolderMaps(Dictionary<uint, List<uint>> Npcs, Dictionary<uint, List<uint>> Objects);

    /// <summary>Which warps each NPC and event object holds: directly, or through a greeting, a topic menu or an event array.</summary>
    private static HolderMaps Holders(Bench bench)
    {
        var game = bench.Game;
        var warps = game.GetExcelSheet<Warp>()!;
        var pre = game.GetExcelSheet<PreHandler>()!;
        var topics = game.GetExcelSheet<TopicSelect>()!;
        var arrays = game.GetExcelSheet<ArrayEventHandler>()!;
        void Collect(uint e, int depth, List<uint> into)
        {
            if (e == 0 || depth > 3) return;
            if (e >> 16 == 2)
            {
                if (warps.HasRow(e) && warps.GetRow(e).TerritoryType.RowId != 0 && !into.Contains(e)) into.Add(e);
            }
            else if (pre.GetRowOrDefault(e) is { } p) Collect(p.Target.RowId, depth + 1, into);
            else if (topics.GetRowOrDefault(e) is { } topic) foreach (var s in topic.Shop) Collect(s.RowId, depth + 1, into);
            else if (arrays.GetRowOrDefault(e) is { } array) foreach (var d in array.Data) Collect(d.RowId, depth + 1, into);
        }
        var npcs = new Dictionary<uint, List<uint>>();
        foreach (var n in game.GetExcelSheet<ENpcBase>()!)
        {
            var list = new List<uint>();
            foreach (var d in n.ENpcData) Collect(d.RowId, 0, list);
            if (list.Count > 0) npcs[n.RowId] = list;
        }
        var objects = new Dictionary<uint, List<uint>>();
        foreach (var o in game.GetExcelSheet<EObj>()!)
        {
            var list = new List<uint>();
            Collect(o.Data.RowId, 0, list);
            if (list.Count > 0) objects[o.RowId] = list;
        }
        return new HolderMaps(npcs, objects);
    }

    /// <summary>The zone's part of each town aethernet: its shards (and aetheryte) placed here, and the members that are arrivals only.</summary>
    private static List<LinkNetwork>? Town(Bench bench, uint territory, List<PlacedMarker> markers, Func<uint, Vector3?> landing)
    {
        var rows = bench.Game.GetExcelSheet<Aetheryte>()!.Where(a => a.AethernetGroup != 0 && a.Territory.RowId == territory).ToList();
        if (rows.Count < 2) return null;
        var placed = markers.Where(m => m.Type == LayoutReader.Aetheryte && m.Shown).GroupBy(m => m.BaseId).ToDictionary(g => g.Key, g => g.First().At);
        var list = new List<LinkNetwork>();
        foreach (var group in rows.GroupBy(r => r.AethernetGroup))
        {
            var stops = new List<NetworkStop>();
            foreach (var row in group.OrderBy(r => r.Order).ThenBy(r => r.RowId))
            {
                var arrival = row.Level.Count > 0 ? landing(row.Level[0].RowId) : null;
                var place = row.AethernetName.RowId != 0 ? row.AethernetName.RowId : row.PlaceName.RowId;
                if (placed.TryGetValue(row.RowId, out var at))
                    stops.Add(new NetworkStop(new LinkHolder(LinkTrigger.Aetheryte, row.RowId), at, arrival ?? at, row.RowId, place, 0, 0));
                else if (arrival is { } only)
                    stops.Add(new NetworkStop(new LinkHolder(LinkTrigger.Aetheryte, row.RowId), only, only, row.RowId, place, 0, 0, ArrivalOnly: true));
            }
            if (stops.Count(s => !s.ArrivalOnly) >= 1 && stops.Count >= 2) list.Add(new LinkNetwork(territory, LinkTableKind.Shard, stops));
        }
        return list.Count > 0 ? list : null;
    }

    /// <summary>A housing district's aethernet: every shard of both halves (the half from the row's name).</summary>
    private static LinkNetwork? Housing(Bench bench, uint territory, List<PlacedMarker> markers, Func<uint, Vector3?> landing, Lumina.Excel.ExcelSheet<PlaceName> places)
    {
        var rows = bench.Game.GetExcelSheet<HousingAethernet>()!.Where(r => r.TerritoryType.RowId == territory).ToDictionary(r => r.RowId);
        if (rows.Count == 0) return null;
        var eobjs = bench.Game.GetExcelSheet<EObj>()!;
        var stops = new List<NetworkStop>();
        var seen = new HashSet<(uint, int, int)>();
        foreach (var m in markers.Where(m => m.Type == LayoutReader.EventObject))
        {
            if (eobjs.GetRowOrDefault(m.BaseId) is not { } o || !rows.TryGetValue(o.Data.RowId, out var row)) continue;
            if (!seen.Add((m.BaseId, (int)MathF.Round(m.At.X), (int)MathF.Round(m.At.Z)))) continue;
            var name = places.GetRowOrDefault(row.PlaceName.RowId)?.Name.ExtractText() ?? "";
            var half = name.EndsWith("Subdivision", StringComparison.Ordinal) ? 1 : 0;
            stops.Add(new NetworkStop(new LinkHolder(LinkTrigger.Object, m.BaseId), m.At, landing(row.Level.RowId) ?? m.At, row.RowId, row.PlaceName.RowId, 0, half));
        }
        stops.Sort((a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.At.X.CompareTo(b.At.X));
        return stops.Count >= 2 ? new LinkNetwork(territory, LinkTableKind.HousingShard, stops) : null;
    }

    /// <summary>A Cosmic Exploration zone's cosmoliner stops, each with the development grade it exists from.</summary>
    private static LinkNetwork? Cosmoliners(Bench bench, uint territory, List<PlacedMarker> markers)
    {
        var groups = bench.Game.GetSubrowExcelSheet<WKSAetheryteObjectGroup>()!;
        // The group's first column is the stop's event object, the second the grade it exists from.
        var stopOf = new Dictionary<uint, (uint Row, uint Place, int Grade)>();
        foreach (var stop in bench.Game.GetExcelSheet<WKSAetheryte>()!)
        {
            if (stop.Name.RowId == 0 || !groups.HasRow(stop.ObjectGroup.RowId)) continue;
            foreach (var member in groups.GetRow(stop.ObjectGroup.RowId))
                if (member.Unknown0 != 0) stopOf.TryAdd(member.Unknown0, (stop.RowId, stop.Name.RowId, member.Unknown1));
        }
        var stops = new List<NetworkStop>();
        var seen = new HashSet<uint>();
        foreach (var m in markers.Where(m => m.Type == LayoutReader.EventObject))
        {
            if (!stopOf.TryGetValue(m.BaseId, out var s) || !seen.Add(m.BaseId)) continue;
            stops.Add(new NetworkStop(new LinkHolder(LinkTrigger.Object, m.BaseId), m.At, m.At, s.Row, s.Place, s.Grade, 0));
        }
        stops.Sort((a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.Trigger.Id.CompareTo(b.Trigger.Id));
        return stops.Count >= 2 ? new LinkNetwork(territory, LinkTableKind.Cosmoliner, stops) : null;
    }

    /// <summary>
    /// The links of one zone as one-way pairs for the bench's reach: every warp, and within each network every stop to
    /// every other (from a stop one can leave from to another's arrival).
    /// </summary>
    public static List<(string Name, Vector3 From, Vector3 To)> Pairs(LinkTable table, uint territory)
    {
        var list = new List<(string, Vector3, Vector3)>();
        foreach (var w in table.Warps.Where(w => w.Territory == territory))
            list.Add(($"{LinkTable.Name(w.Kind)} warp {w.Warp} ({(w.Holder.Type == LinkTrigger.Npc ? "NPC" : "object")} {w.Holder.Id}) \"{w.Question}\"", w.From, w.To));
        foreach (var n in table.Networks.Where(n => n.Territory == territory))
            foreach (var a in n.Stops.Where(s => !s.ArrivalOnly))
                foreach (var b in n.Stops.Where(s => s.Row != a.Row))
                    list.Add(($"{LinkTable.Name(n.Kind)} {a.Row} -> {b.Row}{(n.Kind == LinkTableKind.Cosmoliner ? string.Create(CultureInfo.InvariantCulture, $" (grade {b.Grade})") : "")}", a.At, b.Arrival));
        return list;
    }
}
