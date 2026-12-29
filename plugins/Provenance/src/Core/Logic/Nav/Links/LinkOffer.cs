using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Nav.Links;

/// <summary>What the game says now about whether links can be taken (read on the framework thread, handed over as plain answers).</summary>
public sealed record LinkFacts
{
    /// <summary>Links that failed this session.</summary>
    public IReadOnlySet<uint> Bad { get; init; } = new HashSet<uint>();

    /// <summary>Whether a quest (its <c>Quest</c> row) is done.</summary>
    public Func<uint, bool> QuestDone { get; init; } = _ => true;

    /// <summary>A town's aethernet: whether an <c>Aetheryte</c> row is attuned.</summary>
    public Func<uint, bool> Attuned { get; init; } = _ => true;

    /// <summary>
    /// A housing district's aethernet: whether a stop (its <c>PlaceName</c>) is attuned, as the district's list last showed
    /// it; null when not known (the game keeps no other record Provenance can read).
    /// </summary>
    public Func<uint, bool?> HousingAttuned { get; init; } = _ => null;

    /// <summary>The gil in the bags; null when not read.</summary>
    public long? Gil { get; init; }

    /// <summary>The highest level any of the character's classes has; null when not read.</summary>
    public int? HighestLevel { get; init; }

    /// <summary>A Cosmic Exploration zone's development grade now (a <c>WKSDevGrade</c> row); null when it can't be read.</summary>
    public int? Grade { get; init; }

    /// <summary>The link's holder should be in sight and isn't (a quest NPC, an object a stage hasn't put there).</summary>
    public Func<NavLink, bool> HolderMissing { get; init; } = _ => false;

    public bool Fighting { get; init; }

    /// <summary>Bound by a duty.</summary>
    public bool InDuty { get; init; }

    /// <summary>
    /// A Cosmic Exploration zone (its <c>TerritoryIntendedUse</c>): its cosmoliners and elevators stay offered whatever
    /// duty flag the zone sets (which ones it sets isn't known).
    /// </summary>
    public bool CosmicZone { get; init; }
}

/// <summary>Which of a zone's links the planner is offered now.</summary>
public static class LinkOffer
{
    /// <summary>
    /// The links that can be taken now: none in a fight or a duty (in a Cosmic Exploration zone its cosmoliners and
    /// elevators all the same, whatever duty flag it sets); never one that failed this session; their quests
    /// done, and not one whose holder the story has taken away; none asking for a level no class of the character has (whether the game
    /// goes by the class worn isn't known, so a lower one worn doesn't rule it out); a Cosmic stop or elevator only from its
    /// development grade on (none needing a grade when the grade can't be read); a town's aethernet only between attuned stops (a gate or landing is only arrived at, nothing to attune);
    /// a district's stop not when its list showed it locked; and not when the holder should be in sight and isn't.
    /// One whose fare is more than the bags hold isn't offered either.
    /// What the trip's own <paramref name="rules"/> leave out isn't offered: both kinds of shard on a direct trip, even when all
    /// stops are attuned, and links that cost gil on a trip another plugin asked for.
    /// </summary>
    public static IReadOnlyList<NavLink> Usable(IReadOnlyList<NavLink> all, LinkFacts f, LinkRules rules)
    {
        if (f.Fighting || f.InDuty && !f.CosmicZone || all.Count == 0) return Array.Empty<NavLink>();
        var usable = new List<NavLink>(all.Count);
        foreach (var l in all)
        {
            if (rules.NoShards && l.Kind is LinkTableKind.Shard or LinkTableKind.HousingShard) continue;
            if (rules.NoPaid && l.Paid) continue;
            if (f.Gil is { } gil && l.Gil > gil) continue;
            if (f.InDuty && l.Kind is not (LinkTableKind.Cosmoliner or LinkTableKind.Elevator)) continue;
            if (f.Bad.Contains(l.Id)) continue;
            if (!QuestsDone(l, f)) continue;
            if (l.GoneAfter != 0 && f.QuestDone(l.GoneAfter)) continue;
            if (f.HighestLevel is { } level && level < l.Level) continue;
            if (l.Grade > 0 && !(f.Grade is { } grade && grade >= l.Grade)) continue;
            if (l.Kind == LinkTableKind.Shard && (!f.Attuned(l.FromStop) || !l.ToGate && !f.Attuned(l.Stop))) continue;
            if (l.Kind == LinkTableKind.HousingShard && f.HousingAttuned(l.Place) == false) continue;
            if (l.Holder.Type != LinkTrigger.Pad && f.HolderMissing(l)) continue;
            usable.Add(l);
        }
        return usable;
    }

    private static bool QuestsDone(NavLink l, LinkFacts f)
    {
        foreach (var q in l.Quests)
            if (!f.QuestDone(q)) return false;
        return true;
    }
}
