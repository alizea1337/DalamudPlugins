using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>What a fisher's own mission counts, what of it our fish data knows, and how the angler fishes it.</summary>
/// <param name="Catch">The angler's mission mode for it (the angler job's <c>Mission</c>).</param>
/// <param name="Counting">The fish that count, by item id: those it names, or every fish at its hole; empty when that isn't known (any fish counts).</param>
/// <param name="Known">The counting fish our fish data knows (tug, hookset, bait, mooch chain).</param>
/// <param name="Area">The fish at its hole our fish data knows.</param>
/// <param name="SkipReason">Why the loop can't fish it, for the Cosmic Exploration page; null when it can.</param>
public sealed record FisherPlan(MissionCatch Catch, IReadOnlyList<uint> Counting, IReadOnlyList<FishInfo> Known, IReadOnlyList<FishInfo> Area, string? SkipReason)
{
    /// <summary>The counting fish our data doesn't know (by item id).</summary>
    public IEnumerable<uint> Unknown => Counting.Where(id => Known.All(k => k.ItemId != id));
}

/// <summary>
/// A fisher's own missions, worked out from the catalog and the fish data. Which fish count goes by the kind: the
/// specified-fish kind counts the fish it asks for; collectables and number-and-size count the fish it scores; the size
/// kinds count the fish they score, or every fish at the hole when they name none; variety and "so many fish" count every
/// fish at the hole. Bait is the mission's own (the one matching the fish's own bait when it hands out two); the fish's
/// own only when the mission hands out none. Pure.
/// </summary>
public static class FisherMissions
{
    /// <summary>The fish that count for the mission (item ids); empty when that's every fish at a hole whose fish aren't known.</summary>
    public static IReadOnlyList<uint> CountingFish(CosmicMission m)
    {
        var named = m.WorkGoal switch
        {
            GatherGoal.FishSpecified => m.Targets.Select(t => t.ItemId).ToList(),
            GatherGoal.FishCollectables or GatherGoal.FishCollectablesLimitedBait or GatherGoal.FishNumberAndSize => m.ScoredItems.ToList(),
            GatherGoal.FishLargest or GatherGoal.FishLargestLimitedBait or GatherGoal.FishSize => m.ScoredItems.ToList(),
            _ => new List<uint>(),
        };
        if (named.Count > 0 || m.WorkGoal == GatherGoal.FishSpecified) return named.Distinct().ToList();
        return m.AreaFish.Distinct().ToList();
    }

    /// <summary>
    /// The bait to cast for a fish (for a mooched fish, the bait of the first fish of its chain): the mission's bait that
    /// is that fish's own, else the mission's first; the fish's own when the mission hands out none (0 when unknown).
    /// </summary>
    public static uint BaitFor(CosmicMission m, FishInfo fish, Func<uint, FishInfo?> fishData)
    {
        var tackle = fish.Mooch.Count > 0 && fishData(fish.Mooch[0]) is { } first ? first : fish;
        if (m.Baits.Count == 0) return tackle.Bait;
        foreach (var b in m.Baits)
            if (b.ItemId == tackle.Bait && tackle.Bait != 0) return b.ItemId;
        return m.Baits[0].ItemId;
    }

    /// <summary>
    /// The mission's fishing: what counts, what our data knows of it, the angler's mission mode, and why it can't be
    /// fished when it can't (a kind the loop doesn't do; the fish it asks for or scores aren't in our fish data; no bait).
    /// "So many fish" is fished by hooking whatever bites (every fish counts), and so is a mission naming no fish whose
    /// hole's fish aren't all known (a variety mission: fewer known than the kinds it asks for).
    /// </summary>
    public static FisherPlan Plan(CosmicMission m, Func<uint, FishInfo?> fishData, Func<uint, int>? pouch = null)
    {
        var goal = m.WorkGoal;
        var counting = CountingFish(m);
        var known = counting.Select(fishData).OfType<FishInfo>().Where(f => !f.Spear).ToList();
        var area = m.AreaFish.Select(fishData).OfType<FishInfo>().Where(f => !f.Spear).ToList();
        var firstBait = m.Baits.Count > 0 ? m.Baits[0].ItemId : 0;

        string? skip = null;
        if (!m.IsFisherMission) skip = m.ClassJob == 18 && m.SecondClassJob == 0 ? m.WorkProblem ?? goal.SkipReason() ?? L("Not a fisher mission") : L("Not a fisher mission");
        else if (goal == GatherGoal.FishSpecified && (counting.Count == 0 || known.Count < counting.Count))
            skip = L("The fish it asks for aren't in Provenance's fish data");
        else if (Named(goal, m) && known.Count == 0)
            skip = L("The fish it scores aren't in Provenance's fish data");

        // Hook whatever bites on "so many fish" (every fish counts), and where nothing is named and the hole's fish aren't
        // all known (a variety mission: fewer known than the kinds it asks for).
        var anyFish = goal == GatherGoal.FishAny || !Named(goal, m) && (goal.CountsVariety()
            ? known.Count < Math.Max(1, m.FishVariety)
            : known.Count == 0 || known.Count < counting.Count);
        var targets = anyFish ? [] : Tackle(m, known, fishData, pouch);
        if (skip == null && (anyFish ? firstBait == 0 : targets.All(t => t.Bait == 0)))
            skip = L("No bait is known for its fish");

        var catchSpec = new MissionCatch
        {
            Targets = targets,
            AnyFish = anyFish,
            Bait = anyFish ? firstBait : 0,
            Variety = goal.CountsVariety(),
            KeepCollectables = goal.FishCollectables(),
            Large = goal.ScoresSize(),
            StellarHookset = m.Objective?.Action is StellarAction.StellarHookset or StellarAction.MasteryHookset,
            HooksetAction = m.Objective?.Action == StellarAction.MasteryHookset ? FishingIds.MasteryHookset : FishingIds.StellarHookset,
            HooksetBite = m.Objective?.Action == StellarAction.MasteryHookset ? (Tug.Legendary, 17) : null,
            Multihook = m.Objective?.Action == StellarAction.Multihook,
            LimitedBait = goal.LimitedBait() || m.BaitBudget > 0,
        };
        return new FisherPlan(catchSpec, counting, known, area, skip);
    }

    // Recorded bait pools and mooch chains at the Sprouting Cisterns (Fisherman's Horizon's Auxesia fishing guide).
    private static List<MissionTargetFish> Tackle(CosmicMission m, List<FishInfo> known, Func<uint, FishInfo?> fishData, Func<uint, int>? pouch)
    {
        var targets = known.Select(f => new MissionTargetFish(f, BaitFor(m, f, fishData))).ToList();
        if (!m.Mastery) return targets;
        var refined = m.Baits.FirstOrDefault(b => !b.Unlimited);
        var standard = m.Baits.FirstOrDefault(b => b.Unlimited);
        if (refined == null || standard == null) return targets;
        if (pouch == null || pouch(refined.ItemId) > 0)
        {
            if (m.Objective?.Text == 315 && refined.ItemId == 52250)
                return targets.Where(t => t.Fish.ItemId is 52218 or 52219).Select(t => t with { Bait = refined.ItemId }).ToList();
            if (m.Objective?.Text == 317 && refined.ItemId == 52252)
                return targets.Where(t => t.Bait == refined.ItemId).ToList();
            return targets;
        }
        if (pouch(standard.ItemId) <= 0) return targets;
        if (m.Objective?.Text == 316 && standard.ItemId == 52248)
        {
            // The ordinary cosmoleech hooks Shroud in a Bottle. Mooch that for the Botanitrout which the collectables take.
            if (fishData(52224) == null) return [];
            return targets.Where(t => t.Fish.Mooch.SequenceEqual([52221u]))
                .Select(t => new MissionTargetFish(t.Fish with { Mooch = [52224, 52221] }, standard.ItemId)).ToList();
        }
        return targets.Select(t => t with { Bait = standard.ItemId }).ToList();
    }

    /// <summary>
    /// Why the loop can't take a fisher's mission, or null when it can: what <see cref="Plan"/> says, then its fishing
    /// hole missing from the fish data, then no place to stand known for its area (the run never guesses one).
    /// </summary>
    public static string? SkipReason(FisherPlan plan, bool holeKnown, bool standsKnown)
        => plan.SkipReason
           ?? (!holeKnown ? L("Its fishing hole isn't in Provenance's fish data")
               : !standsKnown ? L("No place to stand is known for its area") : null);

    /// <summary>The mission hands out bait that runs out (by its kind, or by the counts it hands out).</summary>
    public static bool HasLimitedBait(CosmicMission m) => m.Goal.LimitedBait() || m.BaitBudget > 0;

    /// <summary>The bait the angler casts for a mission's fishing: the one bait of "any fish", else each target's.</summary>
    public static IReadOnlyList<uint> CastBaits(MissionCatch c)
        => (c.AnyFish ? new[] { c.Bait } : c.Targets.Select(t => t.Bait)).Where(b => b != 0).Distinct().ToList();

    /// <summary>
    /// The bait at hand (<paramref name="have"/>: bags and Cosmopouch) that the angler can cast for the mission, all of it
    /// together: only the baits its fishing uses (<see cref="CastBaits"/>), so a bait it hands out but never casts doesn't
    /// count as bait left.
    /// </summary>
    public static int BaitLeft(MissionCatch c, Func<uint, int> have) => CastBaits(c).Sum(id => Math.Max(0, have(id)));

    /// <summary>The mission counts the fish of its hole (it names none), so a fish landed that isn't one of them says the hole may be the wrong one.</summary>
    public static bool CountsHole(CosmicMission m) => !Named(m.WorkGoal, m);

    /// <summary>The kind counts fish it names (the specified fish, or a scored list), rather than the hole's.</summary>
    private static bool Named(GatherGoal goal, CosmicMission m)
        => goal == GatherGoal.FishSpecified || goal is not (GatherGoal.FishVariety or GatherGoal.FishVarietyLimitedBait or GatherGoal.FishAny) && m.ScoredItems.Count > 0;
}

/// <summary>
/// What a fisher's mission has caught so far, across every session and stand of it: which fish still count (for the
/// angler's <c>Counts</c>) and how many more the mission wants (its <c>Left</c>). A variety kind counts each kind of fish
/// once; the specified-fish kind each fish up to the number asked for; "so many fish" every counting fish; collectable
/// kinds only collectables. Kinds scored by size or collectability want more until the run's stop rules end the mission.
/// </summary>
public sealed class FisherTally
{
    private readonly CosmicMission mission;
    private readonly HashSet<uint> counting;
    private readonly Dictionary<uint, int> caught = new();

    public FisherTally(CosmicMission mission)
    {
        this.mission = mission;
        counting = FisherMissions.CountingFish(mission).ToHashSet();
    }

    /// <summary>Counting fish caught so far, all together.</summary>
    public int Total { get; private set; }

    /// <summary>Different counting fish caught so far.</summary>
    public int Kinds => caught.Count;

    /// <summary>How many of a fish were caught (counting ones only).</summary>
    public int Caught(uint fish) => caught.GetValueOrDefault(fish);

    /// <summary>Notes a landed fish; false when it doesn't count (another fish, a non-collectable on a collectable mission, a kind already caught).</summary>
    public bool Add(uint fish, int amount, bool collectable = false)
    {
        if (amount <= 0 || !Counts(fish) || mission.WorkGoal.FishCollectables() && !collectable) return false;
        caught[fish] = caught.GetValueOrDefault(fish) + amount;
        Total += amount;
        return true;
    }

    /// <summary>A fish still counts: it's one of the mission's (any fish where they aren't known), not a kind already caught on a variety mission, not caught as often as asked for.</summary>
    public bool Counts(uint fish)
    {
        if (counting.Count > 0 && !counting.Contains(fish)) return false;
        if (mission.Goal.CountsVariety()) return !caught.ContainsKey(fish);
        if (mission.Goal == GatherGoal.FishSpecified)
            return mission.Targets.Where(t => t.ItemId == fish).Sum(t => t.Count) > caught.GetValueOrDefault(fish);
        return true;
    }

    /// <summary>How many more fish the mission wants; <see cref="int.MaxValue"/> for kinds that go on until the stop rules end them.</summary>
    public int Left => mission.Goal switch
    {
        GatherGoal.FishVariety or GatherGoal.FishVarietyLimitedBait => Math.Max(0, Math.Max(1, mission.FishVariety) - Kinds),
        GatherGoal.FishAny => Math.Max(0, Math.Max(1, mission.FishCount) - Total),
        GatherGoal.FishSpecified => mission.Targets.GroupBy(t => t.ItemId).Sum(g => Math.Max(0, g.Sum(t => t.Count) - caught.GetValueOrDefault(g.Key))),
        _ => int.MaxValue,
    };

    /// <summary>"3 of 4 kinds", "12 of 18 fish", "2 of 3 asked for", "5 caught" for the status line and the log.</summary>
    public string Describe() => mission.Goal switch
    {
        GatherGoal.FishVariety or GatherGoal.FishVarietyLimitedBait => L($"{Kinds} of {mission.FishVariety} kinds"),
        GatherGoal.FishAny => L($"{Total} of {mission.FishCount} fish"),
        GatherGoal.FishSpecified => L($"{mission.Targets.Sum(t => Math.Min(t.Count, caught.GetValueOrDefault(t.ItemId)))} of {mission.Targets.Sum(t => t.Count)} asked for"),
        _ => L($"{Total} caught"),
    };
}
