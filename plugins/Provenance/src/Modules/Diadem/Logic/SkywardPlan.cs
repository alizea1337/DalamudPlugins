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

    public static uint? Next(IEnumerable<uint> classes, IReadOnlyDictionary<uint, int> scores, int target,
        IReadOnlyDictionary<uint, string>? skipped = null)
    {
        foreach (var job in classes)
            if (skipped?.ContainsKey(job) != true && (!scores.TryGetValue(job, out var score) || score < target)) return job;
        return null;
    }
}
