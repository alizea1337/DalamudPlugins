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

internal sealed record RelicTrade(RelicCollectable Source, uint Component);

/// <summary>One stage from free bag stock. Rebuild after each payment, including shared fishing quotas.</summary>
internal sealed class RelicPlan
{
    public uint Spare { get; private init; }
    public string? Problem { get; private set; }
    public bool Ready => Problem == null;
    public List<RelicHold> Items { get; } = [];
    public RelicTrade? Trade { get; private set; }
    public RelicQuality? Low { get; private set; }

    public static RelicPlan From(uint job, RelicStage stage, RelicStock stock, RelicRunState? run = null)
    {
        var plan = new RelicPlan { Spare = stock.Spare(job, stage) };
        if (!stock.Loaded) plan.Problem = L("Wait for your equipment, Armoury Chest and bags to load.");
        else if (stock.Unique(stage.Previous) is not { Count: 1, Protected: false, Hq: false, Rating: null } tool
            || tool.Job != job || stock.Count(stage.Tool) != 0 || stock.Reservations.Held(stage.Previous, false, RelicExchange.Owner) > 0)
            plan.Problem = L("Check the previous tool. Keep one genuine copy without glamour, materia or gearset protection.");
        else if (plan.Spare == 0) plan.Problem = L("Bring a spare main hand you can equip on this class.");

        foreach (var component in stage.Components)
        {
            var held = stock.BagCount(component.Item);
            var usable = Math.Min(component.Quantity, stock.FreeInBags(component.Item));
            if (held > 0 && stock.Source(component.Item, usable) == null)
                plan.Problem ??= L("Check for protected, reserved or split stacks of components in your bags.");
            if (usable > 0) plan.Items.Add(new(component.Item, usable, false));
            var need = component.Quantity - usable;
            foreach (var source in component.Sources)
            {
                if (need <= 0) break;
                // The shop can offer any copy of an item. Never guess which rating another activity reserved.
                if (stock.Reservations.HeldCollectables(source.Item, RelicExchange.Owner) != 0) continue;
                var copies = stock.Slots.Where(s => s.Place == RelicPlace.Bag && s.Item == source.Item && s.Rating.HasValue).ToList();
                if (copies.Count == 0 || copies.Any(s => s.Protected || s.Hq)) continue;
                var units = 0;
                foreach (var slot in copies)
                {
                    var rating = slot.Rating!.Value;
                    if (RelicQuality.Review(source.Item, rating, source.Rating) is { } low && run?.Approved(low) != true
                        && run?.Keeping(low) != true
                        && (plan.Low == null || low.Payout < plan.Low.Payout)) plan.Low = low;
                    units += source.Rating.Payout(rating) * slot.Count;
                }
                if (units == 0) continue;
                plan.Items.Add(new(source.Item, copies.Sum(s => s.Count), true));
                plan.Trade ??= new(source, component.Item);
                need -= units;
            }
            if (need > 0) plan.Problem ??= L("Bring the missing components or enough unreserved collectables to your bags.");
        }
        return plan;
    }
}
