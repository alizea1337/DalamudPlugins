using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Logic;

internal readonly record struct SkywardAchievement(uint Id, uint Key, uint Category, uint ClassCategory, uint Threshold);

internal sealed record SkywardTiers(uint AchievementId, int First, int Second, int Third)
{
    public static string Unreadable => L("The Skyward achievement data couldn't be read.");

    // Each class has its own category and key. Only tier III targets the individual ClassJobCategory.
    public static Dictionary<uint, SkywardTiers> Find(IEnumerable<SkywardAchievement> rows)
    {
        var candidates = new List<(uint Job, SkywardTiers Tiers)>();
        foreach (var category in rows.GroupBy(r => r.Category))
        {
            if (category.Select(r => r.ClassCategory).Where(id => id != 0).Distinct().ToArray() is not [var target]) continue;
            var job = target - 1;
            if (!ClassJobs.IsCrafter(job) && !ClassJobs.IsGatherer(job)) continue;
            foreach (var group in category.GroupBy(r => r.Key))
            {
                if (group.OrderBy(r => r.Threshold).ToArray() is not [var a, var b, var c] ||
                    a.ClassCategory != 0 || b.ClassCategory != 0 || c.ClassCategory != target ||
                    a.Threshold == 0 || a.Threshold >= b.Threshold || b.Threshold >= c.Threshold ||
                    c.Threshold > int.MaxValue || a.Id == 0 || b.Id == 0 || c.Id == 0) continue;
                candidates.Add((job, new(c.Id, (int)a.Threshold, (int)b.Threshold, (int)c.Threshold)));
            }
        }
        // Fishing also has unrelated three-tier counters. Skyward shares all three thresholds across classes.
        // Leave missing and ambiguous series out so the self-check can name the affected class.
        return candidates.GroupBy(c => (c.Tiers.First, c.Tiers.Second, c.Tiers.Third))
            .Where(series => series.Select(c => c.Job).Distinct().Count() > 1)
            .SelectMany(series => series).GroupBy(c => c.Job).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Tiers);
    }

    public int Tier(int target) => target >= Third ? 3 : target >= Second ? 2 : target >= First ? 1 : 0;
    public int Clamp(int target) => Math.Clamp(target, 1, Third);
}

internal readonly record struct SkywardReply(uint Id, uint Current, uint Maximum);

/// <summary>Achievement progress occupies a single shared slot. A previous reply can survive a failed request.</summary>
internal sealed class SkywardRead(ulong character, SkywardTiers tiers, SkywardReply? previous)
{
    private long? unchangedAfter;

    // The client can leave Loaded set throughout a request. Don't reuse the old value on the sending frame.
    public void RequestStarted(long? loadedAt = null)
    {
        if (loadedAt == null) previous = null;
        else unchangedAfter = loadedAt + 500;
    }

    public int? Accept(ulong owner, SkywardReply reply, long now = long.MaxValue)
        => owner != 0 && owner == character && (reply != previous || now >= unchangedAfter) &&
            reply.Id == tiers.AchievementId && reply.Maximum == tiers.Third
            ? (int)Math.Min(reply.Current, reply.Maximum) : null;
}

internal enum ScoreResult { Wait, Retry, Confirmed, NoIncrease, Blocked }

/// <summary>One deadline across all samples. Only a post-trade check needs to see an increase.</summary>
internal sealed class SkywardCheck(DateTime start, int? before = null, int? ceiling = null)
{
    private readonly DateTime until = start.AddSeconds(15);
    public int? Before => before;
    public int? Last { get; private set; }

    public static SkywardCheck AfterTrade(DateTime now, IReadOnlyDictionary<uint, int> confirmed, uint job, int? ceiling = null)
        => new(now, confirmed.TryGetValue(job, out var score) ? score : null, ceiling);

    public ScoreResult Poll(DateTime now, int? score)
    {
        if (now <= until && score is { } current)
        {
            Last = current;
            if (before == null || current > before || before == ceiling && current == before) return ScoreResult.Confirmed;
        }
        if (now >= until) return Last.HasValue ? ScoreResult.NoIncrease : ScoreResult.Blocked;
        return score.HasValue ? ScoreResult.Retry : ScoreResult.Wait;
    }
}

internal sealed record SkywardOption(uint Id, int Points, int Batch, double SecondsPerItem, uint Weather = 0)
{
    public double PointsPerHour => Points * 3600d / (SecondsPerItem * Batch);

    public int TripSets(int shortfall, int scrips, int room, bool fishing)
    {
        var sets = SkywardPlan.Sets(shortfall, Points, Batch, scrips, room);
        if (Weather != 0) return Math.Min(sets, 1);
        // Aim to return after twenty minutes of fishing, always with a complete inspection set.
        return fishing ? Math.Min(sets, Math.Max(1, (int)(1200 / (Batch * SecondsPerItem)))) : sets;
    }
}

/// <summary>One Diadem material of a delivery: the raw item, how many one craft needs, its inspection set size and scrips per
/// set, and the approved items for it already in the bags (shared by every delivery that uses it).</summary>
internal readonly record struct CraftMaterial(uint Id, int Amount, int Batch, int Scrips, int InBags = 0);

/// <summary>One craft of a delivery: its points, Potkin's scrips and the Diadem materials it needs.</summary>
internal sealed record CraftCost(uint Id, int Points, int PotkinScrips, IReadOnlyList<CraftMaterial> Materials);

internal enum SkywardWork { Read, Inspect, Deliver, Done }
internal enum SkywardFailure { RefuseRecipe, SkipClass, Stop }

internal sealed class SkywardStockWait
{
    private uint job;
    private DateTime until;

    public bool Expired(uint current, DateTime now)
    {
        if (job != current) { job = current; until = now.AddMinutes(2); }
        return now >= until;
    }

    public void Clear() => job = 0;
}

internal sealed class SkywardWeather
{
    private readonly HashSet<uint> depleted = [];
    private uint lastKnown;
    public uint Current { get; private set; }
    public IReadOnlySet<uint> Depleted => depleted;

    public void Clear()
    {
        Current = lastKnown = 0;
        depleted.Clear();
    }

    public void Observe(uint weather)
    {
        Current = weather;
        if (weather == 0 || weather == lastKnown) return;
        lastKnown = weather;
        depleted.Clear();
    }

    public void Empty(DiademTarget target)
    {
        if (target.Weather != 0 && target.Weather == Current) depleted.Add(target.ItemId);
    }
}

internal static class SkywardPlan
{
    public static SkywardFailure CounterFailure(bool windowOpen, bool recipeRefused, bool beforeTrade)
        => windowOpen ? SkywardFailure.Stop
            : recipeRefused ? SkywardFailure.RefuseRecipe
            : beforeTrade ? SkywardFailure.SkipClass : SkywardFailure.Stop;

    public static SkywardFailure SupplyFailure(DiademOrder order)
        => order.SafetyStop ? SkywardFailure.Stop
            : order.NeedsReview || order.Result != DiademResult.Unavailable ? SkywardFailure.SkipClass
            : SkywardFailure.RefuseRecipe;

    public static SkywardWork Work(uint job, int? score, int target)
        => score == null ? SkywardWork.Read : score >= target ? SkywardWork.Done :
            ClassJobs.IsGatherer(job) ? SkywardWork.Inspect : SkywardWork.Deliver;

    public static double SecondsPerLandItem(DiademTarget item, IReadOnlyList<DiademNode> nodes, double gatheredPerMinute)
    {
        var seconds = 60 / Math.Max(0.1, gatheredPerMinute);
        if (item.Weather != 0) return seconds;
        // A node without the wanted item still has to be worked to advance that path.
        int route = 0, paying = 0;
        foreach (var node in nodes)
        {
            if (node.Territory != DiademNodes.CurrentTerritory || node.Job != item.Job || node.Weather != 0 || DiademNodes.Skysteel(node.Point)) continue;
            route++;
            if (node.Slots.Any(slot => slot.Item == item.ItemId)) paying++;
        }
        return paying > 0 ? seconds * route / paying : 0;
    }

    public static int ToInspect(int held, int before, int limit, int batch, int scrips, int room)
        => batch <= 0 || scrips <= 0 || room < scrips ? 0
            : InspectionReceipt.Quantity(held - before, Math.Min(limit, room / scrips * batch), batch);

    // A supporting gatherer already at tier III can supply ingredients, but no further score can be attributed.
    // The primary class never has this exception. A capped ingredient still requires the exact bag receipt.
    public static string? TurnInProblem(int before, int after, int? ingredientCeiling = null)
        => after > before || before == ingredientCeiling && after == before ? null
        : L($"Skyward score did not increase after the hand-in. Before {before:N0}, after {after:N0}.");

    public static string? BeforeTradeProblem(int expected, int actual) => actual == expected ? null
        : L($"The skyward score changed from {expected:N0} to {actual:N0} before the hand-in. Check your items and restart.");

    public static SkywardOption? Best(IEnumerable<SkywardOption> choices, uint weather, IReadOnlySet<uint>? refused = null)
        => choices.Where(c => refused?.Contains(c.Id) != true && c.Points > 0 && c.Batch > 0 && c.SecondsPerItem > 0 && double.IsFinite(c.SecondsPerItem)
                && (c.Weather == 0 || c.Weather == weather))
            .OrderByDescending(c => c.PointsPerHour).ThenBy(c => c.Id).FirstOrDefault();

    // At most a hundred items per visit, in whole sets, leaving room for every scrip.
    public static int Sets(int shortfall, int points, int batch, int scrips, int room)
        => shortfall <= 0 || points <= 0 || batch <= 0 || scrips <= 0 || room <= 0 ? 0
            : Math.Min(1 + (shortfall - 1) / points, Math.Min(Math.Max(1, 100 / batch), room / scrips));

    // How many more items (or sets) at this many points each reach the target.
    public static int ItemsToTarget(int shortfall, int pointsPerItem)
        => shortfall <= 0 || pointsPerItem <= 0 ? 0 : 1 + (shortfall - 1) / pointsPerItem;

    // Raw items held from an earlier trip, inspected in whole sets that leave room for their scrips.
    public static int HeldInspection(int held, int batch, int scripsPerSet, int scripBalance)
    {
        if (held <= 0 || batch <= 0 || scripsPerSet < 0) return 0;
        var sets = held / batch;
        if (scripsPerSet > 0) sets = Math.Min(sets, Math.Max(0, SkybuilderScrips.Cap - scripBalance) / scripsPerSet);
        return sets * batch;
    }

    // One Diadem visit for several materials: gather each but the last in whole sets and stay, gather the last as an
    // ordinary inspected request (it leaves and inspects), then inspect the held ones without gathering them again.
    // Raw items this run already holds for a material count first: a fully held material is only inspected.
    public static List<(T Item, DiademRequest Need)> VisitOrder<T>(IReadOnlyList<(T Item, DiademRequest Need)> trip, Func<T, int> batch,
        Func<T, int> held)
    {
        var all = trip.Select(t => (t.Item, t.Need, Raw: t.Need.RawNeeded(batch(t.Item)))).Select(t => (t.Item, t.Need, t.Raw,
            Held: Math.Clamp(held(t.Item), 0, t.Raw))).ToArray();
        var gather = all.Where(t => t.Held < t.Raw).ToArray();
        var order = new List<(T Item, DiademRequest Need)>();
        foreach (var g in gather.SkipLast(1)) order.Add((g.Item, new DiademRequest(g.Need.ItemId, g.Raw - g.Held, Stay: true)));
        if (gather.Length > 0) order.Add((gather[^1].Item, gather[^1].Need with { Held = gather[^1].Held }));
        foreach (var t in all)
            if (gather.Length == 0 || !EqualityComparer<T>.Default.Equals(t.Item, gather[^1].Item)) order.Add((t.Item, t.Need with { Held = t.Raw }));
        return order;
    }

    // Page previews before a run, without Raphael or the route: an estimate that assumes the top collectability.
    public static RestorationSupply? PreviewSupply(IEnumerable<RestorationSupply> rows, uint job, int level, IReadOnlyCollection<uint>? ticked = null)
        => Deliveries(rows, job, level, ticked ?? []).OrderByDescending(r => r.HighPoints).ThenBy(r => r.RecipeId).FirstOrDefault();

    /// <summary>The deliveries a class may craft for score at its level: the ones the player ticked on the score card, or
    /// all of them when none of the ticks is one the class can make now (none ticked leaves the choice to the run).</summary>
    public static List<RestorationSupply> Deliveries(IEnumerable<RestorationSupply> rows, uint job, int level, IReadOnlyCollection<uint> ticked)
    {
        var eligible = rows.Where(r => r.JobId == job && r.Eligible(level) && r.HighPoints > 0).ToList();
        var chosen = eligible.Where(r => ticked.Contains(r.RecipeId)).ToList();
        return chosen.Count > 0 ? chosen : eligible;
    }

    /// <summary>
    /// Ticks or unticks one of a class's deliveries in the saved list, which holds every class's ticks. With none of the
    /// class's deliveries ticked all of them count as ticked, so unticking one saves the others; ticking the last one back
    /// clears the class's ticks (the run chooses again). The last ticked delivery can't be unticked.
    /// </summary>
    public static bool Toggle(List<uint> ticked, IReadOnlyCollection<uint> eligible, uint recipe)
    {
        var mine = eligible.Where(ticked.Contains).ToHashSet();
        if (mine.Count == 0) mine.UnionWith(eligible);
        if (mine.Contains(recipe))
        {
            if (mine.Count == 1) return false;
            mine.Remove(recipe);
        }
        else mine.Add(recipe);
        ticked.RemoveAll(eligible.Contains);
        if (!eligible.All(mine.Contains)) ticked.AddRange(eligible.Where(mine.Contains));
        return true;
    }

    public static DiademTarget? PreviewTarget(IEnumerable<DiademTarget> targets, uint job, int level, Func<uint, int> points, Func<uint, int> batch)
        => targets.Where(t => t.Job == job && t.Level <= level && t.Weather == 0 && points(t.ItemId) > 0 && batch(t.ItemId) > 0)
            .OrderByDescending(t => (double)points(t.ItemId) / batch(t.ItemId)).ThenBy(t => t.ItemId).FirstOrDefault();

    // Make the planned crafts of the last visit before ranking deliveries that need another visit.
    public static IReadOnlyList<SkywardOption> BatchPool(IReadOnlyList<SkywardOption> options, IReadOnlyDictionary<uint, int> left,
        IReadOnlySet<uint> needsVisit)
    {
        var ready = options.Where(o => left.GetValueOrDefault(o.Id) > 0 && !needsVisit.Contains(o.Id)).ToArray();
        return ready.Length > 0 ? ready : options;
    }

    public static CraftCost[] BatchOrder(IEnumerable<CraftCost> costs, uint first)
        => costs.OrderBy(c => c.Id == first ? 0 : 1).ThenByDescending(c => c.Points).ThenBy(c => c.Id).ToArray();

    // The deliveries for one visit, in the given order, each as many crafts as still fit. Shared by all of them:
    // the score still needed, the scrip room (Potkin's and the inspection sets, counted over the whole visit),
    // the bag slots (a raw and an approved stack per material to gather plus the collectable in hand; collectables are
    // handed in one at a time) and about a hundred raw items, which one craft of the first may exceed.
    // A later delivery with nothing to gather gains nothing from the visit and is left out.
    public static List<(uint Id, int Crafts)> CraftMix(IReadOnlyList<CraftCost> ordered, int shortfall, int scripBalance,
        int freeSlots, int reserveSlots)
    {
        var mix = new List<(uint Id, int Crafts)>();
        var amounts = new Dictionary<uint, (long Amount, int Batch, int Scrips, int InBags)>();
        long potkin = 0;
        foreach (var c in ordered)
        {
            if (shortfall <= 0) break;
            var first = mix.Count == 0;
            if (!first && c.Materials.Count == 0) continue;
            var n = 0;
            if (c.Points > 0 && c.PotkinScrips > 0 && c.Materials.All(m => m.Amount > 0 && m.Batch > 0 && m.Scrips >= 0))
                for (var cap = ItemsToTarget(shortfall, c.Points); n < cap && Fits(c, n + 1, first && n == 0); ) n++;
            if (n == 0)
            {
                if (first) break;
                continue;
            }
            mix.Add((c.Id, n));
            shortfall -= n * c.Points;
            potkin += (long)n * c.PotkinScrips;
            foreach (var m in c.Materials)
                amounts[m.Id] = (amounts.GetValueOrDefault(m.Id).Amount + (long)n * m.Amount, m.Batch, m.Scrips, m.InBags);
        }
        return mix;

        bool Fits(CraftCost c, int crafts, bool oneCraftOfTheFirst)
        {
            var load = new Dictionary<uint, (long Amount, int Batch, int Scrips, int InBags)>(amounts);
            foreach (var m in c.Materials)
                load[m.Id] = (load.GetValueOrDefault(m.Id).Amount + (long)crafts * m.Amount, m.Batch, m.Scrips, m.InBags);
            long raw = 0, inspection = 0, stacks = 0;
            foreach (var (amount, batch, scrips, inBags) in load.Values)
            {
                var sets = (Math.Max(0, amount - inBags) + batch - 1) / batch;
                raw += sets * batch;
                inspection += sets * scrips;
                if (sets > 0) stacks += 2;
            }
            return scripBalance + potkin + (long)crafts * c.PotkinScrips + inspection <= SkybuilderScrips.Cap &&
                stacks + 1 <= freeSlots - reserveSlots && (raw <= 100 || oneCraftOfTheFirst);
        }
    }

    public static string? LockedReason(int level) => level < 80 ? L("Requires level 80") : null;

    public static bool UsesJournal(IEnumerable<uint> ticked) => ticked.Any(ClassJobs.IsCrafter);

    public static string? SupplyProblem(Plan plan, IGameCatalog catalog, long gil, bool fishForReduction, string? fishingProblem)
    {
        if (plan.Missing.FirstOrDefault() is { } missing)
            return L($"Can't obtain {catalog.ItemName(missing.ItemId)}.") + " " + (missing.ManualReason ?? L("Get this material first."));
        if (plan.VendorGil > gil) return L("Buying the ingredients would cost more gil than this run can spend.");
        if (fishingProblem == null) return null;
        var open = plan.Lines.Where(l => l.Remaining > 0).Select(l => (l.ItemId, l.Supply));
        return PlanWork.Of(open, catalog, fishForReduction) == RunWork.Fishing ? fishingProblem : null;
    }

    public static string? AutoHookProblem(OtherPluginState plugins, PluginPauses paused, bool beforeCast = false)
    {
        if (plugins is { AutoHook: true, AutoHookOn: null } || paused.AutoHookStuck)
            return L("Check AutoHook before fishing. Provenance couldn't confirm its setting.");
        return beforeCast && plugins.AutoHookActs ? L("AutoHook is still on. Switch it off before fishing.") : null;
    }

    public static string? FishingProblem(DiademTarget item, bool fisherTicked, int bait, string? blocker)
    {
        if (item.Job != 18) return null;
        if (!fisherTicked) return L("Tick Fisher to catch the fish for this recipe.");
        if (item.Bait == 0 || bait <= 0) return L($"You have no bait for {item.Name}.");
        return blocker;
    }

    public static uint[] Classes(IEnumerable<uint> ticked, Func<uint, int> level)
        => ticked.Where(job => job is >= 8 and <= 18 && LockedReason(level(job)) == null).Distinct().Order().ToArray();

    public static uint Preview(IReadOnlyCollection<uint> ticked, Func<uint, int> level, long[] refresh, long now)
    {
        for (uint job = 8; job <= 18; job++)
            if (now >= refresh[job] && ticked.Contains(job) && level(job) >= 80) return job;
        return 0;
    }

    /// <summary>The run's last line when at least one ticked class was skipped.</summary>
    public static string EndingWithSkips(int classes, IReadOnlyDictionary<uint, string> skipped)
        => skipped.Count < classes ? L($"Skyward score finished. Reached the target with {classes - skipped.Count} of {classes} classes.")
            : L($"Skyward score stopped. No class reached the target. {skipped.Values.First()}");

    public static uint? Next(IEnumerable<uint> classes, IReadOnlyDictionary<uint, int> scores, int target,
        IReadOnlyDictionary<uint, string>? skipped = null)
    {
        foreach (var job in classes)
            if (skipped?.ContainsKey(job) != true && (!scores.TryGetValue(job, out var score) || score < target)) return job;
        return null;
    }
}
