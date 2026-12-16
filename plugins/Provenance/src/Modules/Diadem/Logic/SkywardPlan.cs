using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Character;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Logic;

internal sealed record SkywardTiers(uint AchievementId, int First, int Second, int Third)
{
    public int Tier(int target) => target >= Third ? 3 : target >= Second ? 2 : target >= First ? 1 : 0;
    public int Clamp(int target) => Math.Clamp(target, 1, Third);
}

internal readonly record struct SkywardReply(uint Id, uint Current, uint Maximum);

/// <summary>Achievement progress occupies a single shared slot. A previous reply can survive a failed request.</summary>
internal sealed class SkywardRead(ulong character, SkywardTiers tiers, SkywardReply? previous)
{
    public void RequestStarted() => previous = null;

    public int? Accept(ulong owner, SkywardReply reply)
        => owner != 0 && owner == character && reply != previous && reply.Id == tiers.AchievementId && reply.Maximum == tiers.Third
            ? (int)Math.Min(reply.Current, reply.Maximum) : null;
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

internal static class SkywardPlan
{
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
            if (node.Job != item.Job || node.Weather != 0 || DiademNodes.Skysteel(node.Point)) continue;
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

    public static SkywardOption? Best(IEnumerable<SkywardOption> choices, uint weather)
        => choices.Where(c => c.Points > 0 && c.Batch > 0 && c.SecondsPerItem > 0 && double.IsFinite(c.SecondsPerItem)
                && (c.Weather == 0 || c.Weather == weather))
            .OrderByDescending(c => c.PointsPerHour).ThenBy(c => c.Id).FirstOrDefault();

    // At most a hundred items per visit, in whole sets, leaving room for every scrip.
    public static int Sets(int shortfall, int points, int batch, int scrips, int room)
        => shortfall <= 0 || points <= 0 || batch <= 0 || scrips <= 0 || room <= 0 ? 0
            : Math.Min(1 + (shortfall - 1) / points, Math.Min(Math.Max(1, 100 / batch), room / scrips));

    public static string? LockedReason(int level) => level < 80 ? L("Requires level 80") : null;

    public static uint[] Classes(IEnumerable<uint> ticked, Func<uint, int> level)
        => ticked.Where(job => job is >= 8 and <= 18 && LockedReason(level(job)) == null).Distinct().Order().ToArray();

    public static uint? Next(IEnumerable<uint> classes, IReadOnlyDictionary<uint, int> scores, int target)
    {
        foreach (var job in classes)
            if (!scores.TryGetValue(job, out var score) || score < target) return job;
        return null;
    }
}
