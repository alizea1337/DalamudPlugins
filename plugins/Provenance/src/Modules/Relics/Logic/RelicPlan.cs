using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

public sealed record RelicHold(uint Item, int Count, bool Collectable)
{
    internal bool Matches(ItemReservation entry) => entry.ItemId == Item && !entry.Hq && entry.Collectable == Collectable;
}

internal sealed record RelicQuality(uint Item, int Rating, int Wanted, int Payout, int Best)
{
    public bool CanAccept => Payout > 0;
    public static RelicQuality? Review(uint item, int rating, RelicRating bands)
    {
        var wanted = bands.High > 0 ? bands.High : bands.Mid > 0 ? bands.Mid : bands.Low;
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
    public uint Spare { get; private init; }
    public string? Problem { get; private set; }
    public bool Ready => Problem == null;
    public bool UpdatesGearset { get; private set; }
    public List<RelicHold> Items { get; } = [];
    public RelicTrade? Trade { get; private set; }
    public RelicQuality? Low { get; private set; }
    public RelicQuality? Unpaid { get; private set; }

    public static RelicPlan From(uint job, RelicStage stage, RelicStock stock, RelicRunState? run = null)
    {
        var plan = new RelicPlan { Spare = stock.Spare(job, stage) };
        var ownClass = stock.Gearsets.Any(set => set.Job == job && set.Tool == stage.Previous);
        if (!stock.Loaded) plan.Problem = L("Wait for your equipment, Armoury Chest and bags to load.");
        else if (stock.OtherClass(job, stage.Previous))
            plan.Problem = L("The previous tool is saved in a gearset for another class. Remove it from that gearset first.");
        else if (run == null && ownClass && !stock.GearsetUpdatesAvailable)
            plan.Problem = L("Take the tool out of your gearsets first.");
        else if (run is { Delivered: false, GearsetConsent: false } && (ownClass || run.GearsetHands?.Count > 0))
            plan.Problem = L("The gearset update needs your approval. Choose Forget, then start again to review the exchange.");
        else if (run is { Delivered: false, GearsetHands: not null } && !run.Unchanged(stock))
            plan.Problem = L("The gearset changed. Check it before continuing.");
        if (!plan.Ready) return plan;

        if (stock.Unique(stage.Previous) is not { Count: 1, Hq: false, Rating: null } tool
            || tool.Job != job || stock.Protected(tool) || stock.Count(stage.Tool) != 0 || stock.Reservations.Held(stage.Previous, false, RelicExchange.Owner) > 0)
            plan.Problem = L("Check the previous tool. Keep one genuine, unprotected copy without glamour, dye or materia.");
        else if (plan.Spare == 0) plan.Problem = L("Bring a spare main hand you can equip on this class.");

        foreach (var component in stage.Components)
        {
            var held = stock.BagCount(component.Item);
            var usable = Math.Min(component.Quantity, stock.FreeInBags(component.Item));
            if (held > 0 && stock.Source(component.Item, usable) == null)
                plan.Problem ??= L("Check for protected, reserved or split stacks of components in your bags.");
            if (usable > 0) plan.Items.Add(new(component.Item, usable, false));
            var need = component.Quantity - usable;
            RelicQuality? unpaid = null;
            foreach (var source in component.Sources)
            {
                if (need <= 0) break;
                // The shop can offer any copy of an item. Never guess which rating another activity reserved.
                if (stock.Reservations.HeldCollectables(source.Item, RelicExchange.Owner) != 0) continue;
                var copies = stock.Slots.Where(s => s.Place == RelicPlace.Bag && s.Item == source.Item && s.Rating.HasValue).ToList();
                if (copies.Count == 0 || copies.Any(s => s.Protected || s.Registered || s.Hq)) continue;
                var units = 0;
                foreach (var slot in copies)
                {
                    var rating = slot.Rating!.Value;
                    if (RelicQuality.Review(source.Item, rating, source.Rating) is { } low && run?.Approved(low) != true
                        && run?.Keeping(low) != true
                        && (plan.Low == null || low.Payout < plan.Low.Payout)) plan.Low = low;
                    units += source.Rating.Payout(rating) * slot.Count;
                }
                if (units == 0)
                {
                    unpaid ??= RelicQuality.Review(source.Item, copies.Max(s => s.Rating!.Value), source.Rating);
                    continue;
                }
                plan.Items.Add(new(source.Item, copies.Sum(s => s.Count), true));
                plan.Trade ??= new(source, component.Item);
                need -= units;
            }
            if (need > 0 && plan.Problem == null)
            {
                if (need == component.Quantity - usable) plan.Unpaid = unpaid;
                plan.Problem = L("Bring the missing components or enough unreserved collectables to your bags.");
            }
        }
        plan.UpdatesGearset = plan.Ready && stock.GearsetUpdatesAvailable && ownClass;
        return plan;
    }
}
