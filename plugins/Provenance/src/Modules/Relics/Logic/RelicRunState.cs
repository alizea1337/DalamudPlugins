using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Production;

namespace Provenance.Modules.Relics.Logic;

/// <summary>Owned by exactly one character. No pointers, rendered dialogue or player names survive a frame.</summary>
public sealed class RelicRunState
{
    public uint Job { get; set; }
    public uint Quest { get; set; }
    public uint Previous { get; set; }
    public uint Tool { get; set; }
    public int Gearset { get; set; } = -1;
    public uint GearsetTool { get; set; }
    public Dictionary<int, uint>? GearsetHands { get; set; }
    public bool GearsetConsent { get; set; }
    public bool ManualGearsetUpdate { get; set; }
    public RelicPending? Pending { get; set; }
    public bool Delivered { get; set; }
    public int Converted { get; set; }
    public string? Stopped { get; set; }
    public List<RelicHold> Items { get; set; } = [];
    public Dictionary<uint, List<int>> AcceptedRatings { get; set; } = new();
    public Dictionary<uint, List<int>> KeptRatings { get; set; } = new();
    public int? RetriesLeft { get; set; }
    public Dictionary<string, int> ProductionPasses { get; set; } = new();
    public Dictionary<uint, int> Materials { get; set; } = new();
    public int GilLimit { get; set; }
    public long GilSpent { get; set; }
    public long GilPassFrom { get; set; } = -1;
    public long GilBeforePass { get; set; }
    public long GilDebited { get; set; }
    public Dictionary<uint, Dictionary<int, int>>? SeenLow { get; set; }

    internal void BeginGilPass(long balance)
    {
        GilBeforePass = GilSpent;
        GilPassFrom = balance;
        GilDebited = 0;
    }

    // The displayed vendor price counts even while the balance lags. Never count its debit twice.
    internal void CountGil(long balance, long committed)
    {
        if (GilPassFrom < 0) return;
        GilDebited = Math.Max(GilDebited, GilPassFrom - balance);
        GilSpent = GilBeforePass + Math.Max(committed, GilDebited);
    }

    internal void EndGilPass(long balance)
    {
        CountGil(balance, GilSpent - GilBeforePass);
        GilPassFrom = -1;
    }

    private int Allowance(int current, int security)
    {
        var cap = Math.Min(current, GilLimit);
        return security > 0 ? Math.Min(cap, security) : cap;
    }

    internal long GilLeft(int current, int security) => Math.Max(0, Allowance(current, security) - GilSpent);
    internal bool OverLimit(int current, int security) => GilSpent > Allowance(current, security);

    // Keep the bound through a stop, a logout and a return to a previous shortfall.
    internal bool TryPass(IReadOnlyList<ProductionItem> items)
    {
        if (items.Count == 0 || Delivered || Pending != null) return false;
        var key = string.Join(",", items.OrderBy(i => i.ItemId).Select(i =>
            FormattableString.Invariant($"{i.ItemId}/{i.Hq}/{i.Count}/{i.Collectability}")));
        var passes = ProductionPasses.GetValueOrDefault(key);
        if (passes >= 2) return false;
        ProductionPasses[key] = passes + 1;
        return true;
    }

    // Keep the before-state across the delivery receipt, which clears Pending.
    internal void CaptureGearsets(RelicStock stock)
    {
        GearsetHands = stock.GearsetsToUpdate(Job, Previous).ToDictionary(index => index, _ => Previous);
        ManualGearsetUpdate = !stock.GearsetUpdatesAvailable;
    }

    // Earlier runs also stored the set used to switch class, even when it held a different tool.
    internal void RestoreGearsets()
    {
        if (Gearset >= 0 && GearsetTool != Previous && GearsetHands?.GetValueOrDefault(Gearset) == GearsetTool)
            GearsetHands.Remove(Gearset);
    }

    internal bool Unchanged(RelicStock stock) => GearsetHands != null
        && (Gearset < 0 || GearsetTool != 0 && stock.Gearsets.Any(s => s.Index == Gearset && s.Job == Job && s.Tool == GearsetTool))
        && !stock.OtherClass(Job, Previous)
        && stock.GearsetsToUpdate(Job, Previous).All(GearsetHands.ContainsKey)
        && GearsetHands.All(pair => pair.Value == Previous
            && stock.Gearsets.Any(set => set.Index == pair.Key && set.Job == Job && set.Tool == Previous));

    internal bool CanAnswerDelivery(RelicPhase phase, RelicStage stage, RelicStock stock, uint spare, bool busy, bool gearset)
    {
        if (phase != RelicPhase.Deliver || busy || Delivered
            || Pending is not { Decision: RelicDecision.Deliver, Before: 1, BeforeIncoming: 0 } delivery
            || delivery.Outgoing != Previous || Previous != stage.Previous || delivery.Incoming != Tool || Tool != stage.Tool
            || !Unchanged(stock) || !stock.CanDeliver(Job, stage, spare)) return false;
        return !gearset || GearsetConsent && !ManualGearsetUpdate && !delivery.GearsetAnswered
            && GearsetHands is { Count: > 0 } && stock.Unique(Previous) is { Registered: true };
    }

    internal int NextGearset(RelicStock stock, int current = -1)
    {
        if (!Delivered || Pending != null || ManualGearsetUpdate || !stock.GearsetUpdatesAvailable
            || !stock.Loaded || GearsetHands == null) return -1;
        var first = -1;
        foreach (var set in stock.Gearsets)
        {
            if (set.Job != Job || set.Tool != Previous || GearsetHands.GetValueOrDefault(set.Index) != Previous) continue;
            if (set.Index == current) return current;
            if (first < 0) first = set.Index;
        }
        return first;
    }

    // Advance the saved before-state only after a readback. A later manual change must not requeue this set.
    internal bool ConfirmGearset(Func<int, uint, uint> mainHand)
    {
        if (!Delivered || GearsetHands is not { Count: > 0 } || Pending is not { Decision: RelicDecision.UpdateGearset } update
            || Tool == 0 || update.Incoming != Tool) return false;
        if (update.Gearset == -1) // Legacy saves recorded a single decision for the entire batch.
        {
            if (!GearsetHands.Keys.All(index => mainHand(index, Job) == Tool)) return false;
            foreach (var index in GearsetHands.Keys) GearsetHands[index] = Tool;
        }
        else
        {
            if (update.Outgoing != Previous || GearsetHands.GetValueOrDefault(update.Gearset) != Previous
                || mainHand(update.Gearset, Job) != Tool) return false;
            GearsetHands[update.Gearset] = Tool;
        }
        Pending = null;
        return true;
    }

    internal bool Updated(RelicStock stock) => GearsetHands != null
        && !stock.Gearsets.Any(set => set.Tool == Previous)
        && GearsetHands.Keys.All(index => stock.Gearsets.Contains(new RelicGearset(index, Job, Tool)));

    // False means no input was sent. A throw leaves the decision pending, as does an earlier fired button.
    internal bool Press(RelicPending decision, string button, Action save, Func<bool> press)
    {
        var prior = Pending;
        var priorButton = decision.Button;
        if (button == RelicPending.GearsetYes)
        {
            if (prior != decision || decision.Decision != RelicDecision.Deliver || decision.GearsetAnswered) return false;
            decision.GearsetAnswered = true;
        }
        Pending = decision;
        decision.Button = button;
        save();
        if (press()) return true;
        if (button == RelicPending.GearsetYes) decision.GearsetAnswered = false;
        decision.Button = priorButton;
        Pending = prior;
        return false;
    }

    // The character key belongs to the reservation list. Identical item ids can occur on different characters.
    internal static RelicRunState? ForReservation(IReadOnlyDictionary<ulong, List<ItemReservation>> books,
        IReadOnlyDictionary<ulong, RelicRunState> runs, ItemReservation entry)
    {
        foreach (var (character, list) in books)
            if (list.Contains(entry))
                return runs.TryGetValue(character, out var saved) && saved.StillNeeds(entry) ? saved : null;
        return null;
    }

    internal bool StillNeeds(ItemReservation entry) => !Delivered && Items.Any(item => item.Matches(entry));

    internal bool StillNeeds(ItemReservation entry, RelicStage stage) => StillNeeds(entry)
        && (entry.Collectable ? stage.Components.Any(c => c.Sources.Any(source => source.Item == entry.ItemId))
            : Materials.ContainsKey(entry.ItemId) || stage.Components.Any(c => c.Item == entry.ItemId));

    internal bool Approved(RelicQuality low) => low.CanAccept && AcceptedRatings.TryGetValue(low.Item, out var ratings)
        && ratings.Contains(low.Rating);

    internal bool Accept(RelicQuality low)
    {
        if (Pending != null || !low.CanAccept || Approved(low)) return false;
        KeptRatings.GetValueOrDefault(low.Item)?.Remove(low.Rating);
        if (!AcceptedRatings.TryGetValue(low.Item, out var ratings)) AcceptedRatings[low.Item] = ratings = [];
        ratings.Add(low.Rating);
        return true;
    }

    internal bool Keeping(RelicQuality low) => KeptRatings.TryGetValue(low.Item, out var ratings)
        && ratings.Contains(low.Rating);

    internal void ReviewNewCopy(RelicQuality low)
    {
        AcceptedRatings.GetValueOrDefault(low.Item)?.Remove(low.Rating);
        KeptRatings.GetValueOrDefault(low.Item)?.Remove(low.Rating);
    }

    // Keep the last reading across a logout between a catch and the next inventory observation.
    internal RelicQuality? ObserveCopies(RelicStock stock, RelicStage stage)
    {
        var current = stock.LowCopies(stage);
        RelicQuality? review = null;
        if (SeenLow != null)
            foreach (var (low, count) in current)
            {
                if (count <= (SeenLow.GetValueOrDefault(low.Item)?.GetValueOrDefault(low.Rating) ?? 0)) continue;
                ReviewNewCopy(low);
                review ??= low;
            }
        SeenLow = current.GroupBy(p => p.Key.Item).ToDictionary(g => g.Key, g => g.ToDictionary(p => p.Key.Rating, p => p.Value));
        return review;
    }

    internal bool Retry(int budget, RelicQuality? low = null, bool replace = false)
    {
        if (Pending != null) return false;
        RetriesLeft ??= Math.Clamp(budget, 0, 100);
        if (RetriesLeft <= 0) return false;
        if (low != null && (!low.CanAccept || replace) && !Keeping(low))
        {
            if (!KeptRatings.TryGetValue(low.Item, out var ratings)) KeptRatings[low.Item] = ratings = [];
            ratings.Add(low.Rating);
        }
        RetriesLeft--;
        return true;
    }
}
