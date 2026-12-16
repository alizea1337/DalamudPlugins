using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Production;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

/// <summary>Owned by exactly one character. No pointers, rendered dialogue or player names survive a frame.</summary>
public sealed class RelicRunState
{
    public RelicJourney? Journey { get; set; }
    public bool BetweenStages { get; set; }
    public uint Job { get; set; }
    public uint Quest { get; set; }
    public uint Previous { get; set; }
    public uint Tool { get; set; }
    public uint Coffer { get; set; }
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
    public HashSet<uint> RetryTargets { get; set; } = [];
    public Dictionary<string, int> ProductionPasses { get; set; } = new();
    // A worker never resumes in place. A fresh pass rebuilds these from its own plan.
    internal Dictionary<uint, int> Materials { get; } = new();
    public long GilSpent { get; set; }
    public long ScripSpent { get; set; }
    public RelicPurchase? BaseConsent { get; set; }
    public bool BaseAcquired { get; set; }
    public HashSet<uint> ApprovedVendorItems { get; set; } = [];
    public Dictionary<uint, RelicOrder> VendorQuotes { get; set; } = new();
    public Dictionary<uint, Dictionary<int, int>>? SeenLow { get; set; }

    private RelicApproval? Approval => Journey?.Approved.SingleOrDefault(a => a.Job == Job && a.Quest == Quest
        && a.Previous == Previous && a.Tool == Tool);

    internal bool Approves(RelicStatus status) => Journey == null
        ? status.Plan?.Purchase == null && ApprovedVendorItems.IsSupersetOf(status.VendorItems)
        : status.CanStart && Journey.Covers(RelicApproval.From(Job, status));

    internal bool AllowsOrder(uint item, int count, uint price) => Approval?.Allows(item, count, price) == true;

    internal void Quote(uint item, int count, uint price)
    {
        VendorQuotes[item] = new(item, count, price);
        ReturnPass();
    }

    internal void Ordered(uint item, int count, uint price)
    {
        var orders = Approval!.Purchases;
        var index = orders.FindIndex(p => p.Item == item && p.Price == price);
        orders[index] = orders[index] with { Count = orders[index].Count - count };
        if (VendorQuotes.TryGetValue(item, out var quote))
        {
            if (quote.Count <= count) VendorQuotes.Remove(item);
            else VendorQuotes[item] = quote with { Count = quote.Count - count };
        }
    }

    // Older runs have no item list. Keep the saved exchange and its spending history intact.
    internal bool NeedsPurchaseApproval(RelicStatus status) => !Delivered && Pending == null
        && (Journey != null ? !Approves(status) : status.Plan?.Purchase != null || status.VendorItems.Any());

    internal bool ApprovePurchases(RelicStatus current, RelicStatus shown)
    {
        if (!NeedsPurchaseApproval(current) || !current.MatchesConsent(shown)) return false;
        Journey ??= new() { Jobs = [Job] };
        Journey.Approved.RemoveAll(a => a.Job == Job && a.Quest == Quest);
        Journey.Approved.Add(RelicApproval.From(Job, shown));
        BaseConsent = shown.Plan!.Purchase;
        GearsetConsent = shown.Plan.UpdatesGearset;
        ApprovedVendorItems = shown.VendorItems.ToHashSet();
        return true;
    }

    // The shopper's ledger starts afresh each pass and refunds a declined confirmation.
    private long gilBeforePass;
    internal void BeginGilPass() => gilBeforePass = GilSpent;
    internal void CountGil(long committed) => GilSpent = gilBeforePass + committed;

    internal static int Allowance(int current, int security) => security > 0 ? Math.Min(current, security) : current;

    internal static string? VendorProblem(long needed, int current, int security)
    {
        if (needed <= Allowance(current, security)) return null;
        var securityShort = security > 0 && needed > security;
        return needed <= current
            ? L($"Vendor purchases for this run need {needed:N0} gil in total. The Security limit is lower than \"Gil for relic materials per run\".")
            : securityShort
                ? L($"Vendor purchases for this run need at least {needed:N0} gil in total. Raise \"Gil for relic materials per run\" on the Relics page by {needed - current:N0} gil, and the Security limit to at least {needed:N0} gil.")
                : L($"Vendor purchases for this run need at least {needed:N0} gil in total. Raise \"Gil for relic materials per run\" on the Relics page by {needed - current:N0} gil.");
    }

    internal long GilLeft(int current, int security) => Math.Max(0, Allowance(current, security) - GilSpent);

    // Charge at the start so an interrupted run stays bounded. Only a live purchase refusal undoes the charge.
    private (string Key, HashSet<uint>? Retry)? activePass;

    internal string? BlockPurchase(long cost, int current, int security)
    {
        var problem = VendorProblem(GilSpent + cost, current, security);
        // Only the Relics allowance refunds the pass: a stop at the Security limit is the player's own cap, so it counts.
        if (problem != null && GilSpent + cost > current) ReturnPass();
        return problem;
    }

    private void ReturnPass()
    {
        if (activePass is not { } pass) return;
        if (pass.Retry != null) RetryTargets = pass.Retry;
        else ProductionPasses[pass.Key]--;
        activePass = null;
    }

    internal bool TryPass(IReadOnlyList<ProductionItem> items)
    {
        if (items.Count == 0 || Delivered || Pending != null) return false;
        var key = FormattableString.Invariant($"{Quest}:{Job}");
        // A saved run owns one stage. Both older target keys (with and without counts) used slashes.
        foreach (var (old, used) in ProductionPasses.ToArray())
        {
            if (!old.Contains('/')) continue;
            ProductionPasses.Remove(old);
            ProductionPasses[key] = ProductionPasses.GetValueOrDefault(key) + used;
        }
        var retry = items.All(i => RetryTargets.Contains(i.ItemId)) ? RetryTargets : null;
        RetryTargets = [];
        if (retry == null)
        {
            var passes = ProductionPasses.GetValueOrDefault(key);
            if (passes >= 2) return false;
            ProductionPasses[key] = passes + 1;
        }
        activePass = (key, retry);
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

    // The chosen set may have held a normal main hand while a different set saved the relic.
    internal bool MayRestore(uint current)
    {
        if (Pending != null || Gearset < 0 || current == 0) return false;
        if (!Delivered) return BetweenStages && current == GearsetTool;
        return current != Previous && (GearsetTool == Previous
            ? current == Tool && GearsetHands?.GetValueOrDefault(Gearset) == Tool : current == GearsetTool);
    }

    internal string DeadlineStop(RelicPhase phase, string timeout, Func<uint, string> jobName) =>
        phase is RelicPhase.Check or RelicPhase.ChangeClass && Coffer != 0 && Pending == null
            ? CofferFailed(jobName(Job)) : timeout;

    internal string CofferFailed(string job)
    {
        Coffer = 0;
        return L($"The coffer couldn't be opened. Open it yourself on {job}, then press Continue.");
    }

    internal bool OpenCoffer(RelicStatus status, uint currentJob, bool enabled, Action save, Func<uint, bool> use)
    {
        if (!enabled || Job != currentJob || Delivered || Pending != null || Coffer == 0 || !status.CanStart
            || Journey != null && !Approves(status) || status.Plan?.Coffer != Coffer || status.Next?.Stage is not { Number: 1 } stage
            || stage.Quest != Quest || stage.Previous != Previous || stage.Tool != Tool) return false;

        // The plan proved one free bag coffer and no predecessor. Spend consent before the one item use.
        var pending = new RelicPending
        {
            Decision = RelicDecision.OpenCoffer, Outgoing = Coffer, Incoming = Previous, Before = 1, BeforeIncoming = 0,
        };
        Coffer = 0;
        return Press(pending, "coffer", save, () => use(pending.Outgoing));
    }

    internal bool BuyBase(RelicStatus status, uint currentJob, int limit, Action save, Func<bool> order)
    {
        if (Pending != null || Delivered || BaseAcquired || Coffer != 0 || Job != currentJob || !status.CanStart
            || Journey != null && !Approves(status)
            || status.Next?.Stage is not { Number: 1 } stage || stage.Previous != Previous || stage.Tool != Tool
            || stage.Quest != Quest || status.Plan?.Purchase is not { } offer || offer != BaseConsent
            || status.Balance is not int balance || offer.Problem(balance, limit, ScripSpent) != null) return false;
        return Press(new RelicPending
        {
            Decision = RelicDecision.BuyBase, Outgoing = offer.Currency, Incoming = offer.Item,
            Before = balance, BeforeIncoming = 0, Price = offer.Cost,
        }, "order", save, order);
    }

    internal bool ReceiveBase(RelicStock stock, int? balance)
    {
        if (Pending is not { Decision: RelicDecision.BuyBase, BeforeIncoming: 0, Price: > 0 } order
            || order.Incoming != Previous || BaseConsent?.Item != Previous
            || order.Outgoing != BaseConsent.Currency || order.Price != BaseConsent.Cost
            || order.Before < order.Price || balance != order.Before - order.Price
            || stock.Unique(Previous) is not { Count: 1, Hq: false, Rating: null } tool || tool.Job != Job) return false;
        ScripSpent += order.Price;
        BaseAcquired = true;
        BaseConsent = null;
        Pending = null;
        return true;
    }

    internal bool CanConfirmBase(RelicStatus status, uint currentJob, int limit) =>
        Pending is { Decision: RelicDecision.BuyBase, Button: "order", BeforeIncoming: 0 } order
        && currentJob == Job && !BaseAcquired && !Delivered && status.CanStart && status.Balance == order.Before
        && (Journey == null || Approves(status))
        && status.Next?.Stage is { Number: 1 } stage && stage.Quest == Quest && stage.Tool == Tool
        && stage.Previous == Previous && status.Plan?.Purchase is { } offer && offer == BaseConsent
        && offer.Item == order.Incoming && offer.Currency == order.Outgoing && offer.Cost == order.Price
        && offer.Problem(status.Balance, limit, ScripSpent) == null;

    internal void WithdrawApproval()
    {
        Journey?.Approved.RemoveAll(a => a.Job == Job && a.Quest == Quest);
        BaseConsent = null;
    }

    // Only the player's explicit cancellation can settle a submitted order without a receipt.
    // Once the confirmation was attempted, even that is insufficient.
    internal bool CancelUnconfirmedBase(RelicStock stock, int? balance)
    {
        if (Pending is not { Decision: RelicDecision.BuyBase, Button: "order", BeforeIncoming: 0 } order
            || order.Incoming != Previous || stock.Count(Previous) != 0 || balance != order.Before) return false;
        Pending = null;
        WithdrawApproval();
        return true;
    }

    internal string BaseReceiptProblem(int? count, int? balance)
    {
        var order = Pending!;
        var items = count?.ToString() ?? L("Unknown");
        var after = balance?.ToString() ?? L("Unknown");
        return L($"Expected one starting tool and a charge of {order.Price:N0} Purple Scrips. Tools seen: {items}. Balance before: {order.Before:N0}. Balance now: {after}. Check the exchange. Provenance won’t repeat it.");
    }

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

    internal void HoldMaterials(Plan plan)
    {
        foreach (var line in plan.Lines)
            if (!line.IsTarget && line.Needed > 0) Materials[line.ItemId] = line.Needed;
    }

    internal void ReleaseMaterials(ItemReservations? book)
    {
        book?.ReleaseWhere(e => e.Owner == RelicExchange.Owner && !e.Collectable && Materials.ContainsKey(e.ItemId));
        Items.RemoveAll(i => !i.Collectable && Materials.ContainsKey(i.Item));
        Materials.Clear();
    }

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

    private readonly HashSet<RelicQuality> unreviewed = [];
    private readonly HashSet<uint> loggedBands = [];

    internal string? GatherBand(RelicStage stage, uint item, CollectableState state)
    {
        if (!loggedBands.Add(item)) return null;
        var source = stage.Components.SelectMany(c => c.Sources).FirstOrDefault(s => s.Item == item);
        return source == null ? null : FormattableString.Invariant(
            $"gather item={item} aim={CollectableRotation.Scores(state).Target} relic={source.Rating.Wanted}");
    }

    // At pass start or interruption there is no decision to take the batch yet.
    internal void RecordPassCopies(RelicStock stock, RelicStage stage) => ObserveCopies(stock, stage, producing: true);

    // Invalidate an old decision immediately, but offer one choice for the whole pass once it settles.
    internal IReadOnlyDictionary<RelicQuality, int>? ObserveCopies(RelicStock stock, RelicStage stage,
        bool producing = false, bool resuming = false)
    {
        var current = stock.LowCopies(stage);
        if (SeenLow != null)
            foreach (var (low, count) in current)
            {
                if (count > (SeenLow.GetValueOrDefault(low.Item)?.GetValueOrDefault(low.Rating) ?? 0))
                    ReviewNewCopy(low);
                // A logout or timeout can interrupt the choice after the last catch was already recorded.
                else if (!resuming || Approved(low) || Keeping(low)) continue;
                unreviewed.Add(low);
            }
        SeenLow = current.GroupBy(p => p.Key.Item).ToDictionary(g => g.Key, g => g.ToDictionary(p => p.Key.Rating, p => p.Value));
        if (producing || unreviewed.Count == 0) return null;
        var review = current.Where(p => unreviewed.Contains(p.Key)).ToDictionary();
        unreviewed.Clear();
        return review.Count > 0 ? review : null;
    }

    internal bool Decide(IReadOnlyDictionary<RelicQuality, int> review, bool accept, int budget, RelicStage? replace)
    {
        if (review.Count == 0 || Pending != null) return false;
        if (!accept)
        {
            if (!Retry(budget)) return false;
            foreach (var low in review.Keys)
                if (!low.CanAccept || replace != null) Keep(low);
            // Either species can make up a shared fishing quota. Unrelated targets get no extra pass.
            if (replace != null)
                foreach (var component in replace.Components)
                    if (component.Sources.Any(s => review.Keys.Any(low => low.Item == s.Item)))
                        RetryTargets.UnionWith(component.Sources.Select(s => s.Item));
            return true;
        }
        if (!review.Keys.Any(low => low.CanAccept) || review.Keys.Any(Approved)) return false;
        foreach (var low in review.Keys)
        {
            if (low.CanAccept) Accept(low);
            else Keep(low);
        }
        return true;
    }

    private void Keep(RelicQuality low)
    {
        if (Keeping(low)) return;
        if (!KeptRatings.TryGetValue(low.Item, out var ratings)) KeptRatings[low.Item] = ratings = [];
        ratings.Add(low.Rating);
    }

    internal bool Retry(int budget, RelicQuality? low = null)
    {
        if (Pending != null) return false;
        RetriesLeft ??= Math.Clamp(budget, 0, 100);
        if (RetriesLeft <= 0) return false;
        if (low is { CanAccept: false }) Keep(low);
        RetriesLeft--;
        return true;
    }
}
