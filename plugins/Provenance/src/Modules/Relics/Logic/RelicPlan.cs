using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Production;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

public sealed record RelicHold(uint Item, int Count, bool Collectable, bool Hq = false)
{
    internal bool Matches(ItemReservation entry) => entry.ItemId == Item && entry.Hq == Hq && entry.Collectable == Collectable;
}

internal sealed record RelicQuality(uint Item, int Rating, int Wanted, int Payout, int Best)
{
    public bool CanAccept => Payout > 0;
    public IReadOnlyDictionary<RelicQuality, int> Batch(IReadOnlyDictionary<RelicQuality, int>? review)
        => review != null && review.ContainsKey(this) ? review : new Dictionary<RelicQuality, int> { [this] = 1 };

    public static RelicQuality? Review(uint item, int rating, RelicRating bands)
    {
        var wanted = bands.Wanted;
        return rating >= wanted ? null : new(item, rating, wanted, bands.Payout(rating), bands.Payout(int.MaxValue));
    }
}

internal readonly record struct RelicOffer(int Index, bool CanTrade, RelicQuality? Low = null)
{
    public string? StopReason => Index < 0 && Low == null ? L("The shop won't take the paying copy right now.") : null;
}

internal sealed record RelicTrade(RelicCollectable Source, uint Component)
{
    public bool Pays(int rating) => Source.Rating.Payout(rating) > 0;

    // The slot array and list can be sorted differently. Only index ratings read from the rows themselves.
    public RelicOffer Choose(IReadOnlyList<int> ratings, int selected, ReadOnlySpan<bool> disabled = default,
        IReadOnlyList<int>? rendered = null)
    {
        var paying = ratings.Count(Pays);
        if (paying > 0 && !disabled.IsEmpty && !disabled.Contains(false)) return new(-1, false);
        if (paying < ratings.Count)
        {
            if (paying == 0 || rendered == null || !ratings.Order().SequenceEqual(rendered.Order()))
            {
                var unpaid = ratings.Where(r => !Pays(r)).Max();
                return new(-1, false, RelicQuality.Review(Source.Item, unpaid, Source.Rating));
            }
            ratings = rendered;
        }
        var first = -1;
        for (var i = 0; i < ratings.Count; ++i)
        {
            if (paying < ratings.Count && !Pays(ratings[i])) continue;
            if (!disabled.IsEmpty && disabled[i]) continue;
            if (i == selected) return new(i, true);
            if (first < 0) first = i;
        }
        return new(first, false);
    }
}

/// <summary>One stage from free bag stock. Rebuild after each payment, including shared fishing quotas.</summary>
internal sealed class RelicPlan
{
    // Even when either quality is accepted, the whole payment must be in the chosen quality.
    internal const bool HighQualityForNormal = false;

    public static bool CanProduce(bool exchange, bool make) => exchange && make;

    public uint Spare { get; private init; }
    public uint Coffer { get; private set; }
    public RelicPurchase? Purchase { get; private init; }
    public string? Problem { get; private set; }
    public bool Ready => Problem == null;
    public bool UpdatesGearset { get; private set; }
    public List<RelicHold> Items { get; } = [];
    public List<ProductionItem> Production { get; } = [];
    public bool TradeFirst { get; private set; }

    internal IReadOnlyList<ProductionItem> Batch(int capacity)
    {
        var batch = new List<ProductionItem>();
        foreach (var target in Production)
        {
            if (capacity <= 0) break;
            var count = Math.Min(capacity, target.Count);
            batch.Add(target with { Count = count });
            capacity -= count;
        }
        return batch;
    }

    public RelicBatch? Barter { get; private set; }
    public RelicTrade? Trade { get; private set; }
    public RelicQuality? Low { get; private set; }
    public RelicQuality? Unpaid { get; private set; }

    public static RelicPlan From(uint job, RelicStage stage, RelicStock stock, RelicRunState? run = null, bool produce = false,
        uint coffer = 0, RelicPurchase? purchase = null, LegacyWork? supplies = null)
    {
        var plan = new RelicPlan
        {
            Spare = stock.Spare(job, stage),
            Purchase = purchase?.Item == stage.Previous && coffer == 0 && stage.Number == 1
                && stock.Count(stage.Previous) == 0 ? purchase : null,
        };
        var ownClass = stage.Previous != 0 && stock.Gearsets.Any(set => set.Job == job && set.Tool == stage.Previous);
        if (stage.ExchangeProblem != null) plan.Problem = stage.ExchangeProblem;
        else if (!stock.Loaded) plan.Problem = L("Wait for your equipment, Armoury Chest and bags to load.");
        else if (stage.Previous != 0 && stock.OtherClass(job, stage.Previous))
            plan.Problem = L("The previous tool is saved in a gearset for another class. Remove it from that gearset first.");
        else if (run == null && ownClass && !stock.GearsetUpdatesAvailable)
            plan.Problem = L("Take the tool out of your gearsets first.");
        else if (run is { Delivered: false, GearsetConsent: false } && (ownClass || run.GearsetHands?.Count > 0))
            plan.Problem = L("The gearset update needs your approval. Choose Forget, then start again to review the exchange.");
        else if (run is { Delivered: false, GearsetHands: not null } && !run.Unchanged(stock))
            plan.Problem = L("The gearset changed. Check it before continuing.");
        if (!plan.Ready) return plan;

        if (coffer != 0 && stage.Number == 1 && stock.Count(stage.Previous) == 0
            && stock.Source(coffer, 1) is { Place: RelicPlace.Bag, Count: 1 })
            plan.Coffer = coffer;
        if (stock.Count(stage.Tool) != 0 || stock.Reservations.Held(stage.Previous, false, RelicExchange.Owner) > 0
            || stage.Previous != 0 && supplies?.Buying(stage.Previous) != true && plan.Coffer == 0 && plan.Purchase == null && (stock.Unique(stage.Previous) is not { Count: 1, Hq: false, Rating: null } tool
                || tool.Job != job || stock.Protected(tool)))
            plan.Problem = L("Check the previous tool. Keep one genuine, unprotected copy without glamour, dye or materia.");
        else if (stage.Previous != 0 && plan.Spare == 0) plan.Problem = L("Bring a spare main hand you can equip on this class.");

        if (stage.Series == RelicSeries.Resplendent)
            plan.AddExpertBatch(stage, stock, run, produce, supplies);
        else if (supplies?.BuyNow != null)
        {
            foreach (var component in stage.Components.Select(stock.Payment))
            {
                plan.HoldAvailable(stock, component.Item, component.Quantity, component.Hq);
                var missing = component.Quantity - stock.FreeInBags(component.Item, component.Hq);
                if (missing <= 0) continue;
                if (component.Recipe != null && produce)
                    plan.Production.Add(new(component.Item, component.Hq, missing));
                if (component.Barter is { } barter)
                {
                    plan.HoldAvailable(stock, barter.Item, barter.PerComponent);
                    var raw = barter.PerComponent * missing - stock.FreeInBags(barter.Item);
                    if (raw > 0 && produce) plan.Production.Add(new(barter.Item, false, raw));
                    if (barter.Extra is { } extra) plan.HoldAvailable(stock, extra.Item, (int)extra.Count);
                }
            }
        }
        else
            foreach (var component in stage.Components)
                plan.AddComponent(stock.Payment(component), stock, run, produce);

        // Keep the whole stage reserved, but only preview and make the replacements on a retry.
        if (supplies != null)
            foreach (var (item, count) in supplies.FromStock)
                if (!plan.Items.Any(i => i.Item == item)) plan.HoldAvailable(stock, item, count);
        if (run is { RetryTargets.Count: > 0 } && plan.Production.Any(i => run.RetryTargets.Contains(i.ItemId)))
            plan.Production.RemoveAll(i => !run.RetryTargets.Contains(i.ItemId));

        if (plan.Ready && plan.Coffer == 0 && plan.Purchase == null && plan.Production.Count > 0 && stage.RequiredTool != 0 && stock.Unique(stage.Previous) is not { Usable: true })
            plan.Problem = L("Check that you can equip the previous tool and that it’s repaired.");
        // Quinnana may take any paying copy. A retry never grants consent to trade the original.
        if (plan.Production.Count == 0) plan.Low ??= plan.reviewBeforeTrade;
        plan.TradeFirst = stage.SplitQuotas && plan.Trade != null && plan.Low == null && plan.reviewBeforeTrade == null
            && run?.RetryTargets.Count is not > 0;
        if (run != null) plan.HoldMaterials(stage, stock, run.Materials);
        plan.UpdatesGearset = plan.Ready && stock.GearsetUpdatesAvailable && ownClass;
        return plan;
    }

    private void AddExpertBatch(RelicStage stage, RelicStock stock, RelicRunState? run, bool produce, LegacyWork? supplies)
    {
        var work = supplies?.Batch;
        if (work == null)
        {
            var held = stock.Slots.Select(s => s.Item).Distinct().ToDictionary(id => id, id => stock.FreeInBags(id));
            var copies = stock.Slots.Where(s => s.Place == RelicPlace.Bag && s.Rating.HasValue
                    && stock.Reservations.HeldCollectables(s.Item, RelicExchange.Owner) == 0)
                .Select(s => new RatedItem(s.Item, s.Rating!.Value, s.Count)).ToArray();
            work = ResplendentWork.Plan(stage, held, copies, run);
        }
        if (supplies?.BuyNow == null)
        {
            if (work.Next != null) AddComponent(work.Next, stock, run, produce);
            else if (!work.Buy) AddComponent(stage.Components.Single(), stock, run, false);
            else Problem ??= L("Bring the missing materials for the exchange to your bags.");
        }
        else if (supplies.BuyNow.Offer.Shop == LegacyRows.MaterialA && produce)
        {
            var source = stage.Conversions[0].Sources.Single();
            Production.Add(new(source.Item, false, supplies.BuyNow.Count, source.Rating.Wanted));
        }
        foreach (var hold in work.Holds)
            if (!Items.Any(i => i.Item == hold.Item)) Items.Add(hold);
    }

    private void HoldAvailable(RelicStock stock, uint item, int needed, bool hq = false)
    {
        var count = Math.Min(needed, stock.FreeInBags(item, hq));
        if (count <= 0) return;
        if (stock.Source(item, count, hq) == null)
            Problem ??= L("Check for protected, reserved or split stacks of components in your bags.");
        Items.Add(new(item, count, false, hq));
    }

    private RelicQuality? reviewBeforeTrade;

    private void AddComponent(RelicComponent component, RelicStock stock, RelicRunState? run, bool produce)
    {
        var held = stock.BagCount(component.Item, component.Hq);
        var free = stock.FreeInBags(component.Item, component.Hq);
        var usable = Math.Min(component.Quantity, free);
        if (held > 0 && stock.Source(component.Item, usable, component.Hq) == null)
            Problem ??= L("Check for protected, reserved or split stacks of components in your bags.");
        if (usable > 0) Items.Add(new(component.Item, usable, false, component.Hq));

        var need = component.Quantity - usable;
        if (need > 0 && component.Barter is { } cost)
        {
            var batch = new RelicBatch(cost, component.Item, need);
            var kept = Math.Min(batch.Units, stock.FreeInBags(cost.Item));
            if (kept > 0)
            {
                if (stock.Source(cost.Item, kept) is not { Place: RelicPlace.Bag })
                    Problem ??= L("Check for protected, reserved or split stacks of components in your bags.");
                Items.Add(new(cost.Item, kept, false));
            }
            if (cost.Extra is { } extra)
            {
                var count = checked((int)extra.Count * need);
                if (stock.Source(extra.Item, count) is not { Place: RelicPlace.Bag })
                    Problem ??= L("Bring the missing materials for the exchange to your bags.");
                else Items.Add(new(extra.Item, count, false));
            }
            if (kept == batch.Units) Barter ??= batch;
            else if (produce) Production.Add(new(cost.Item, false, batch.Units - kept));
            else Problem ??= L("Bring the missing materials for the exchange to your bags.");
            return;
        }
        RelicQuality? unpaid = null;
        RelicCollectable? best = null;
        var bestAvailable = 0;
        foreach (var source in component.Sources)
        {
            if (need <= 0) break;
            // The shop can offer any copy of an item. Never guess which rating another activity reserved.
            if (stock.Reservations.HeldCollectables(source.Item, RelicExchange.Owner) != 0) continue;
            var copies = stock.Slots.Where(s => s.Place == RelicPlace.Bag && s.Item == source.Item && s.Rating.HasValue).ToList();
            if (copies.Any(s => s.Protected || s.Registered || s.Hq)) continue;
            if (best == null || source.Rating.Payout(int.MaxValue) > best.Rating.Payout(int.MaxValue))
            {
                best = source;
                bestAvailable = copies.Sum(s => s.Count);
            }
            if (copies.Count == 0) continue;
            var units = Payout(source, copies, run, need, out var setAside);
            if (units == 0)
            {
                unpaid ??= RelicQuality.Review(source.Item, copies.Max(s => s.Rating!.Value), source.Rating);
                continue;
            }
            if (Trade == null)
            {
                Trade = new(source, component.Item);
                reviewBeforeTrade = setAside;
            }
            need -= units;
        }
        if (need <= 0 || !Ready) return;
        if (produce && component.Sources.Count == 0)
            Production.Add(new(component.Item, component.Hq, need));
        else if (produce && best != null && best.Rating.Payout(int.MaxValue) is > 0 and var payout)
        {
            // A shared fishing quota needs just one source for the outstanding units.
            var count = (need + payout - 1) / payout;
            Production.Add(new(best.Item, false, count, best.Rating.Wanted));
            // Protect low copies awaiting review only up to the outstanding target.
            var index = Items.FindIndex(i => i.Item == best.Item && i.Collectable);
            if (index >= 0) Items[index] = Items[index] with { Count = Math.Min(bestAvailable, Items[index].Count + count) };
            else if (bestAvailable > 0) Items.Add(new(best.Item, Math.Min(bestAvailable, count), true));
        }
        else
        {
            if (need == component.Quantity - usable) Unpaid = unpaid;
            Problem = L("Bring the missing components or enough unreserved collectables to your bags.");
        }
    }

    private int Payout(RelicCollectable source, List<RelicSlot> copies, RelicRunState? run, int need, out RelicQuality? setAside)
    {
        setAside = null;
        var units = 0;
        var held = 0;
        // Check every rating for consent, even when the best copies alone already cover the quota.
        foreach (var slot in copies.OrderByDescending(s => s.Rating))
        {
            var rating = slot.Rating!.Value;
            if (RelicQuality.Review(source.Item, rating, source.Rating) is { } low && run?.Approved(low) != true)
            {
                if (run?.Keeping(low) == true)
                {
                    if (low.CanAccept) setAside = low;
                    continue;
                }
                if (Low == null || low.Payout < Low.Payout) Low = low;
            }
            var payout = source.Rating.Payout(rating);
            if (payout <= 0 || units >= need) continue;
            var count = Math.Min(slot.Count, (need - units + payout - 1) / payout);
            held += count;
            units += payout * count;
        }
        if (held > 0) Items.Add(new(source.Item, held, true));
        return units;
    }

    // Intermediates can be either quality. Protect only actual copies, leaving other owners' stock alone.
    private void HoldMaterials(RelicStage stage, RelicStock stock, IReadOnlyDictionary<uint, int> materials)
    {
        foreach (var (item, needed) in materials)
        {
            // A barter spends its copies separately. A recipe's own stock already covers part of its need.
            var missing = needed;
            if (!stage.Components.Any(c => c.Barter?.Item == item || c.Barter?.Extra?.Item == item))
                missing -= Items.Where(i => !i.Collectable && i.Item == item).Sum(i => i.Count);
            if (missing <= 0) continue;
            missing -= HoldMore(item, missing, false);
            if (missing > 0) HoldMore(item, missing, true);
        }

        int HoldMore(uint item, int missing, bool hq)
        {
            var index = Items.FindIndex(i => !i.Collectable && i.Item == item && i.Hq == hq);
            var held = index < 0 ? 0 : Items[index].Count;
            var extra = Math.Min(missing, stock.FreeInBags(item, hq) - held);
            if (extra <= 0) return 0;
            if (index < 0) Items.Add(new(item, extra, false, hq));
            else Items[index] = Items[index] with { Count = held + extra };
            return extra;
        }
    }
}
