using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>A fisher's objective as the game data has it, for <see cref="MissionSpots.Resolve"/>.</summary>
/// <param name="ToDo">Its WKSMissionToDo row.</param>
/// <param name="Index">The objective's fishing index (WKSMissionToDo's unnamed column, <c>Unknown12</c> in Dalamud's Lumina): 1 and up per fisher objective, 0 for everyone else.</param>
/// <param name="Place">Its mission's PlaceName row (WKSMissionUnit.PlaceName: "Weeping Pool").</param>
/// <param name="Wanted">The fish it names (asked for or scored), which must all live at its hole; empty when it names none.</param>
public sealed record SpotObjective(uint ToDo, uint Index, uint Place, IReadOnlyList<uint> Wanted);

/// <summary>A Cosmic Exploration fishing hole from the FishingSpot sheet: its row, its PlaceName and the fish there.</summary>
public sealed record CosmicSpot(uint Id, uint Place, IReadOnlyList<uint> Fish);

/// <summary>
/// Which FishingSpot row a fisher's objective fishes at. Every fisher objective has a hole of its own with fish no other
/// mission has (FishingSpot rows from 10040 up, in the order of the objectives' fishing index), but the rows don't follow
/// the index one to one: each planet's block starts with rows that only name its areas (no fish), and a few rows are
/// empty, so the row is the index plus an offset that grows from planet to planet (10039 on Sinus Ardorum, 10050 and
/// 10051 and 10053 on Phaenna, 10060 on Oizys, 10068 on Auxesia in patch 7.4's data). The offsets come from the data
/// itself: an objective that names its fish is placed at the one hole of its area holding them all, and gives the
/// offset; one that names none takes the offset of the nearest such objective below it, else above it, as long as that
/// row is a hole of the same area with fish that no other index has (objectives sharing an index, like Tool Mastery's, share the hole). Pure: the catalog hands the sheets' rows in.
/// </summary>
public static class MissionSpots
{
    /// <summary>The hole of each objective it could be told for (by WKSMissionToDo row); objectives left out couldn't.</summary>
    public static IReadOnlyDictionary<uint, uint> Resolve(IReadOnlyList<SpotObjective> objectives, IReadOnlyList<CosmicSpot> spots)
    {
        var byId = new Dictionary<uint, CosmicSpot>();
        foreach (var s in spots)
            if (s.Fish.Count > 0) byId[s.Id] = s;

        // Objectives that name their fish: the one hole of their area holding every one of them. A hole two different
        // indices would both claim tells neither: those objectives stay unresolved (each index has a hole of its own).
        var named = new List<(SpotObjective Objective, uint Hole)>();
        foreach (var o in objectives)
        {
            if (o.Index == 0 || o.Wanted.Count == 0) continue;
            var holes = byId.Values.Where(s => s.Place == o.Place && o.Wanted.All(s.Fish.Contains)).Take(2).ToList();
            if (holes.Count == 1) named.Add((o, holes[0].Id));
        }
        var contested = named.GroupBy(n => n.Hole).Where(g => g.Select(n => n.Objective.Index).Distinct().Count() > 1).Select(g => g.Key).ToHashSet();
        var anchors = new List<(uint Index, long Offset)>();
        var found = new Dictionary<uint, uint>();
        // Which index each hole went to.
        var claimed = new Dictionary<uint, uint>();
        foreach (var (o, hole) in named)
        {
            if (contested.Contains(hole)) continue;
            found[o.ToDo] = hole;
            claimed[hole] = o.Index;
            anchors.Add((o.Index, (long)hole - o.Index));
        }
        anchors.Sort((a, b) => a.Index.CompareTo(b.Index));

        // The rest, by index: the nearest anchor's offset below, else above, when it lands on a hole of the same area that
        // no other index has (else the next offset; with none left the objective stays unresolved).
        foreach (var o in objectives.Where(o => o.Index != 0).OrderBy(o => o.Index).ThenBy(o => o.ToDo))
        {
            if (found.ContainsKey(o.ToDo)) continue;
            foreach (var offset in Offsets(anchors, o.Index))
                if (o.Index + offset is var id and > 0 && byId.TryGetValue((uint)id, out var hole) && hole.Place == o.Place
                    && !contested.Contains(hole.Id) && (!claimed.TryGetValue(hole.Id, out var owner) || owner == o.Index))
                {
                    found[o.ToDo] = hole.Id;
                    claimed[hole.Id] = o.Index;
                    break;
                }
        }
        return found;
    }

    /// <summary>The offsets to try for an index: an anchor's at the same index (Tool Mastery's objectives share one), the nearest one's below it, then above it.</summary>
    private static IEnumerable<long> Offsets(List<(uint Index, long Offset)> anchors, uint index)
    {
        long? same = null, below = null, above = null;
        foreach (var a in anchors)
        {
            if (a.Index < index) below = a.Offset;
            else if (a.Index == index) same ??= a.Offset;
            else { above = a.Offset; break; }
        }
        foreach (var offset in new[] { same, below, above }.OfType<long>().Distinct())
            yield return offset;
    }
}
