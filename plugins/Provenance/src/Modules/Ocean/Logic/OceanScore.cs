using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;

namespace Provenance.Modules.Ocean.Logic;

/// <summary>How a spectral current is fished for points (the Teamcraft "Ocean Fishing Scoring" guide's two methods).</summary>
public enum OceanScoreMode
{
    /// <summary>Indigo: catch everything; Double Hook the target, then Identical Cast, Prize Catch and Triple Hook.</summary>
    Combo,
    /// <summary>Ruby: Prize Catch, let every other bite go, Triple Hook the target, repeat.</summary>
    Prize,
    /// <summary>A voyage mission's fish: multi-hook it when it can be told apart.</summary>
    Mission,
    /// <summary>Nothing at the spot can be told apart: catch everything, no multi-hooks (the plan has no targets).</summary>
    CatchAll,
}

/// <summary>A fish worth a multi-hook in this current, on the bait the run casts with.</summary>
/// <param name="Share">The part of its bite window no other fish with its tug shares (<see cref="OceanBites.IdentifiableShare"/>).</param>
/// <param name="Value">Points × the lower Triple Hook yield × <paramref name="Share"/>: what ranks the targets.</param>
/// <param name="Prize">Worth keeping Prize Catch for (the Ruby method): the first target, and one worth at least half as much.</param>
public sealed record OceanScoreTarget(uint ItemId, Tug Tug, int Points, int DoubleHook, int TripleHook, double Share, double Value, bool Prize);

/// <summary>The current's plan: its targets (best first, may be empty), the bait and every fish that bites on it here now.</summary>
public sealed record OceanScorePlan(OceanScoreMode Mode, uint Bait, IReadOnlyList<OceanScoreTarget> Targets, IReadOnlyList<OceanFishFacts> Pool)
{
    public int RankOf(uint fish)
    {
        for (var i = 0; i < Targets.Count; i++)
            if (Targets[i].ItemId == fish) return i;
        return -1;
    }

    /// <summary>The bite read on the windows of the plan's bait; refused when the cast went out with another bait or a fish.</summary>
    public OceanBiteRead Read(RodSnapshot rod)
    {
        if (rod.Cast is { Context.Mooch: true } || rod.Bait != 0 && rod.Bait != Bait) return new OceanBiteRead(0, OceanBiteRefusal.OtherBait, []);
        return OceanBites.Identify(Pool, Bait, rod.Tug, rod.SinceCast, rod.Intuition);
    }
}

/// <summary>Chooses the targets of a spectral current (finding F2). Pure.</summary>
public static class OceanScore
{
    /// <summary>Backups besides the first target.</summary>
    public const int Backups = 2;

    // Targets the Teamcraft "Ocean Fishing Scoring" guide (https://guides.ffxivteamcraft.com/guide/ocean-fishing-points,
    // 2026-04-25) names over a fish that scores more per hook but bites much less often (bite rates are unpublished, so
    // points × yield can't see it): One River's Gensui Shrimp and Crowshadow Mussel over Ginrin Goshiki and Un-Namazu,
    // the Cieldalaes' Titanshell Crab, and the Bloodbrine Sea's Skaldminni at night ("significantly less rare than
    // Quartz Hammerhead"). They rank first whenever they can be told apart.
    private static readonly Dictionary<uint, VoyageTime> GuideFirst = new()
    {
        [40591] = VoyageTime.Always,                      // Gensui Shrimp
        [40594] = VoyageTime.Always,                      // Crowshadow Mussel
        [32065] = VoyageTime.Sunset | VoyageTime.Night,   // Titanshell Crab
        [32087] = VoyageTime.Night,                       // Skaldminni
    };

    /// <summary>
    /// The current's targets among <paramref name="candidates"/> (fish that can be caught here now on their bait): those
    /// worth a multi-hook (Double Hook yield 2 or more) that can be told apart on their bait, ranked by
    /// <see cref="OceanScoreTarget.Value"/> (the guide's picks first). The first decides the bait; backups are the next
    /// best that bite on it too. The mode follows the region (Ruby: <see cref="OceanScoreMode.Prize"/>). Null when no
    /// candidate can be told apart.
    /// </summary>
    public static OceanScorePlan? Rank(IEnumerable<(OceanFishFacts Facts, uint Bait)> candidates, IReadOnlyCollection<OceanFishFacts> hole, VoyageTime time)
    {
        var list = candidates.Where(c => c.Facts.DoubleHook.Low >= 2 && !c.Facts.NeedsIntuition).ToList();
        var first = list.Select(c => (c.Facts, c.Bait, Value: Value(c.Facts, c.Bait, OceanBites.Pool(hole, time, c.Bait))))
            .Where(c => c.Value > 0)
            .OrderByDescending(c => Guided(c.Facts.ItemId, time)).ThenByDescending(c => c.Value).ThenBy(c => c.Facts.ItemId)
            .Select(c => ((OceanFishFacts, uint)?)(c.Facts, c.Bait)).FirstOrDefault();
        if (first is not var (primary, bait)) return null;
        var pool = OceanBites.Pool(hole, time, bait);
        var ranked = list.Where(c => c.Facts.Bites.ContainsKey(bait))
            .Select(c => Target(c.Facts, bait, pool))
            .Where(t => t.Share > 0)
            .OrderByDescending(t => t.ItemId == primary.ItemId).ThenByDescending(t => Guided(t.ItemId, time))
            .ThenByDescending(t => t.Value).ThenBy(t => t.ItemId)
            .Take(1 + Backups).ToList();
        var best = ranked[0].Value;
        ranked = ranked.Select((t, i) => t with { Prize = i == 0 || t.Value >= best / 2 }).ToList();
        return new OceanScorePlan(primary.Region == OceanRegion.Ruby ? OceanScoreMode.Prize : OceanScoreMode.Combo, bait, ranked, pool);
    }

    /// <summary>A mission's fish as the only target, when it can be told apart on its bait (else none).</summary>
    public static OceanScorePlan MissionPlan(OceanFishFacts? fish, uint bait, IReadOnlyCollection<OceanFishFacts> hole, VoyageTime time)
    {
        var pool = OceanBites.Pool(hole, time, bait);
        var targets = fish != null && fish.DoubleHook.Low >= 2 && Target(fish, bait, pool) is { Share: > 0 } t ? new[] { t with { Prize = true } } : [];
        return new OceanScorePlan(OceanScoreMode.Mission, bait, targets, pool);
    }

    private static bool Guided(uint fish, VoyageTime time) => GuideFirst.TryGetValue(fish, out var times) && (times & time) != 0;

    private static double Value(OceanFishFacts fish, uint bait, IReadOnlyList<OceanFishFacts> pool) => Target(fish, bait, pool).Value;

    /// <summary>The fish as a target on this bait; its value is points × Triple Hook yield × the share of its bites that can be told apart.</summary>
    private static OceanScoreTarget Target(OceanFishFacts fish, uint bait, IReadOnlyList<OceanFishFacts> pool)
    {
        var share = OceanBites.IdentifiableShare(pool, fish, bait);
        return new OceanScoreTarget(fish.ItemId, fish.Tug, fish.Points, fish.DoubleHook.Low, fish.TripleHook.Low, share,
            fish.Points * fish.TripleHook.Low * share, false);
    }
}
