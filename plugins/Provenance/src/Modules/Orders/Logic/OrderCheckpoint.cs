using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Orders.Logic;

/// <summary>What the player agreed to replace. The editor can change lines in place before the next frame.</summary>
internal sealed class OrderReplacement(Order current)
{
    private readonly string name = current.Name;
    private readonly List<OrderLine> lines = Favourites.CopyLines(current.Lines);
    private readonly (int, ulong, int)[] timed = Progress(current).ToArray();

    private static IEnumerable<(int, ulong, int)> Progress(Order order) => order.Lines
        .SelectMany((line, i) => line.TimedGathered?.Select(t => (i, t.Key, t.Value)) ?? []);

    internal bool Matches(Order order) => current == order && name == order.Name
        && Favourites.SameLines(lines, order.Lines) && Progress(order).SequenceEqual(timed);
}

internal readonly record struct RecoveredStock(uint Item, long Requested, int Held, int High, int Gain, int HighGain,
    int Counted, int CountedHigh, bool MixedQuality);

internal sealed record RecoveryPreview(OrderCheckpoint Saved, RecoveredStock[] Items, uint Job, int Budget, PlanningSettings Settings,
    Dictionary<uint, long> Timed)
{
    // Timed Make More uses saved slot credit, even for items that have since left the bags.
    // Reject a reloaded favourite with lost credit, or gains the interrupted run never confirmed.
    // What the run had finished is done on the order and no longer gathered: its credit is settled.
    internal bool TimedVerified => Saved.Timed.Count(Unfinished) == Timed.Count(Unfinished)
        && Timed.Where(Unfinished).All(t => Saved.Timed.TryGetValue(t.Key, out var saved) && t.Value == saved
            && Items.All(i => i.Item != t.Key || t.Value >= Math.Min(i.Gain, i.Requested)));

    private bool Unfinished(KeyValuePair<uint, long> timed) => Saved.Finished?.Contains(timed.Key) != true;

    // Planner caps each gain at the amount visible under the selected stock sources.
    internal bool CanResume => TimedVerified && Settings.StockInventory
        && Items.All(i => !i.MixedQuality && i.Gain <= i.Counted && i.HighGain <= i.CountedHigh);

    internal bool Accepts(RecoveryPreview? current, Order order) =>
        CanResume && current is { CanResume: true } && ReferenceEquals(Saved, current.Saved) && Saved.Matches(order)
        && Budget == current.Budget && Job == current.Job && Settings == current.Settings && Items.SequenceEqual(current.Items);
}

/// <summary>One order, and only its target counts. Material needs are replanned against fresh inventory.</summary>
public sealed record OrderCheckpoint(Order Original, Dictionary<uint, int> All, Dictionary<uint, int> Hq,
    Dictionary<uint, int> Retainers, bool Saddlebag, uint Job, DateTime StartedUtc)
{
    public Dictionary<uint, long> Timed { get; set; } = new();
    // Older checkpoints tracked the normal saddlebag flag but not the extra pair of pages.
    public bool? PremiumSaddlebag { get; set; }

    internal OrderCheckpoint WithSaddlebag(SaddlebagAddition added) => this with
    {
        All = added.Include(All, high: false, targetsOnly: true),
        Hq = added.Include(Hq, high: true, targetsOnly: true),
        Saddlebag = true, PremiumSaddlebag = added.IncludesPremium,
    };

    /// <summary>A legacy order acquires the observed page count on its first successful resume only.</summary>
    internal bool PinPremium(bool? observed)
    {
        if (!Saddlebag || PremiumSaddlebag.HasValue || !observed.HasValue) return false;
        PremiumSaddlebag = observed;
        return true;
    }

    public Dictionary<uint, int> Exchanged { get; set; } = new();
    // Retainer IDs remembered when the run began (no names). Null in older checkpoints.
    public List<ulong>? KnownRetainers { get; set; }
    // The most each retainer not known at the start was seen holding of each item (StockGains.Observe). Null in older checkpoints.
    public Dictionary<ulong, Dictionary<uint, int>>? SeenNewRetainers { get; set; }
    // The order's items in the Armoury Chest and worn when the run began, all of them and the high-quality ones: new gear goes there.
    // Null in older checkpoints, and then gear there isn't counted.
    public Dictionary<uint, int>? Gear { get; set; }
    public Dictionary<uint, int>? GearHq { get; set; }
    // Items the run had made in full when it stopped: they are done on the order. Null in older checkpoints.
    public List<uint>? Finished { get; set; }
    public PreparedOrders? Prepared { get; set; }
    // Older checkpoints have only the preparation ID. Editing a batch keeps that ID but releases its stock rule.
    public bool? Combined { get; set; }

    internal static Dictionary<uint, long> TimedFor(Order order, ulong character, Func<uint, bool> timed) =>
        order.Lines.Where(l => l.Quantity > 0).GroupBy(l => l.ItemId)
            .Where(g => timed(g.Key) && g.All(l => l.Mode == OrderMode.MakeMore))
            .ToDictionary(g => g.Key, g => g.Sum(l => (long)(l.TimedGathered?.GetValueOrDefault(character) ?? 0)));

    internal static OrderCheckpoint Capture(Order order, IReadOnlyDictionary<uint, int> all, IReadOnlyDictionary<uint, int> hq,
        IReadOnlyDictionary<uint, int> retainers, bool saddlebag, uint job, DateTime startedUtc, PreparedOrders? prepared = null,
        IEnumerable<ulong>? knownRetainers = null, IReadOnlyDictionary<(uint Item, bool Hq), int>? gear = null)
    {
        var original = QueuePrep.Copy(order);
        var targets = original.Lines.Select(l => l.ItemId).Distinct().ToArray();
        Dictionary<uint, int> Counts(IReadOnlyDictionary<uint, int> values) =>
            targets.ToDictionary(id => id, id => values.GetValueOrDefault(id));
        var batch = prepared?.Matches(order) == true ? prepared : null;
        return new(original, Counts(all), Counts(hq), Counts(retainers), saddlebag, job, startedUtc)
        {
            Prepared = batch?.Copy(),
            Combined = batch != null,
            KnownRetainers = knownRetainers?.ToList(),
            SeenNewRetainers = knownRetainers == null ? null : new(),
            Gear = gear == null ? null : targets.ToDictionary(id => id, id => gear.GetValueOrDefault((id, false))),
            GearHq = gear == null ? null : targets.ToDictionary(id => id, id => gear.GetValueOrDefault((id, true))),
        };
    }

    /// <summary>The gear at the start as a run counts it; null: not known.</summary>
    internal Dictionary<(uint Item, bool Hq), int>? GearAtStart()
        => Gear == null || GearHq == null ? null
            : Gear.Select(g => ((g.Key, false), g.Value)).Concat(GearHq.Select(g => ((g.Key, true), g.Value))).ToDictionary(g => g.Item1, g => g.Value);

    /// <summary>A retainer's inventory as just read: one not known at the start keeps the most it held (<see cref="StockGains.Observe"/>).</summary>
    internal void Observe(ulong retainer, IReadOnlyDictionary<uint, int> items)
    {
        if (KnownRetainers != null && !KnownRetainers.Contains(retainer)) StockGains.Observe(SeenNewRetainers ??= new(), retainer, items);
    }

    // Use the active order, including its per-character timed gathering progress. Never replace edits.
    internal bool Matches(Order order) => SameOrder(order) && !Reopened(order);

    private bool SameOrder(Order order) => Original.PreparationId == order.PreparationId
        && (Original.PreparationId != null || Original.Name == order.Name)
        && Favourites.SameLines(Original.Lines, order.Lines);

    /// <summary>Notes what the run made in full: open when it ended, and done on the order now.</summary>
    /// <param name="open">The items still to be made before the order was marked.</param>
    internal void NoteFinished(IEnumerable<uint> open, Order order)
        => Finished = (Finished ?? []).Union(open.Where(id => !order.Lines.Any(l => l.ItemId == id && IsOpenMakeMore(l)))).ToList();

    /// <summary>The same order, but an item the run had finished is to be made again. Its first copies count as this run's gain, so resuming would make none.</summary>
    internal bool MadeAgain(Order order) => SameOrder(order) && Reopened(order);

    private bool Reopened(Order order) => Finished is { Count: > 0 } finished && order.Lines.Any(l => IsOpenMakeMore(l) && finished.Contains(l.ItemId));

    /// <summary>What the run had finished is done again, so it can be resumed on this order, timed gathering progress and all.</summary>
    internal void TakeBackMakeAgain(Order order) => MarkFinished(order);

    private void MarkFinished(Order order)
    {
        foreach (var line in order.Lines.Where(l => IsOpenMakeMore(l) && Finished?.Contains(l.ItemId) == true)) line.Done = true;
    }

    // Restock lines are never done.
    private static bool IsOpenMakeMore(OrderLine line) => line.Open && line.Mode == OrderMode.MakeMore;

    // The checkpoint knows totals, not which lines earned them. Never invent missing slot credit. What was finished is loaded as done.
    internal bool CanLoadOrder => Timed.All(t => t.Value == 0 || Finished?.Contains(t.Key) == true);

    internal Order? LoadOrder(OrderQueue queue)
    {
        if (!CanLoadOrder) return null;
        if (Prepared?.Matches(Original) == true) queue.Prepared = Prepared.Copy();
        var order = QueuePrep.Copy(Original);
        MarkFinished(order);
        return order;
    }

    internal RecoveredStock[] Compare(IReadOnlyDictionary<uint, int> all, IReadOnlyDictionary<uint, int> hq,
        IReadOnlyDictionary<uint, int> retainers, IReadOnlyDictionary<uint, int> counted, IReadOnlyDictionary<uint, int> countedHigh,
        IReadOnlyDictionary<ulong, IReadOnlyDictionary<uint, int>>? byRetainer = null, IReadOnlyDictionary<(uint Item, bool Hq), int>? gear = null)
    {
        var gearBefore = gear == null ? null : GearAtStart();
        // What came to the Armoury Chest since is held, though the bags and the stock settings don't show it.
        int InChest(uint item, bool high) => gearBefore == null ? 0
            : Math.Max(0, gear!.GetValueOrDefault((item, high)) - gearBefore.GetValueOrDefault((item, high)));
        var firstSeen = KnownRetainers == null || byRetainer == null ? null : StockGains.FirstSeen(byRetainer, KnownRetainers);
        var seen = KnownRetainers == null || byRetainer == null ? null : StockGains.SeenTotals(SeenNewRetainers, byRetainer, KnownRetainers);
        var gains = gearBefore == null ? new StockGains(All, Hq, all, hq, Retainers, retainers, Exchanged, firstSeen, seen)
            : new StockGains(StockGains.WithGear(All, gearBefore, false), StockGains.WithGear(Hq, gearBefore, true),
                StockGains.WithGear(all, gear!, false), StockGains.WithGear(hq, gear!, true), Retainers, retainers, Exchanged, firstSeen, seen);
        return Original.Lines.Where(l => l.Open).GroupBy(l => l.ItemId).Select(group => new RecoveredStock(group.Key,
            group.Sum(l => (long)l.Quantity), all.GetValueOrDefault(group.Key) + InChest(group.Key, false),
            hq.GetValueOrDefault(group.Key) + InChest(group.Key, true),
            gains.Of(group.Key, false), gains.Of(group.Key, true),
            counted.GetValueOrDefault(group.Key) + InChest(group.Key, false), countedHigh.GetValueOrDefault(group.Key) + InChest(group.Key, true),
            group.Any(l => l.Hq) && group.Any(l => !l.Hq))).ToArray();
    }
}
