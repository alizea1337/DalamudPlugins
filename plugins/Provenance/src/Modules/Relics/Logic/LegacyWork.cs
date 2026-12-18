using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

internal sealed record LegacyAccount(bool BuyBack, uint Company, int Rank, int SealLimit,
    IReadOnlySet<uint>? Achievements, IReadOnlySet<uint> Books);

public sealed record RelicSupplyOrder(RelicPurchase Offer, int Count)
{
    internal long Cost => (long)Count * Offer.Cost;
    internal bool Seals => Offer.Company != 0;
    internal bool Covers(RelicSupplyOrder next) => Offer == next.Offer && next.Count > 0 && Count >= next.Count;
    internal int Batch => Math.Min(Count, Seals ? 1 : Offer.Shop == LegacyRows.MaterialA ? ResplendentWork.Batch : 99);
}

/// <summary>Prices and limits are re-read for each order and confirmation. A quoted full stage is
/// distinct from the small amount that can be bought before the next inventory read.</summary>
internal sealed class LegacyWork(RelicReading reading)
{
    private readonly LegacyAccount account = reading.Legacy ?? new(false, 0, 0, 0, new HashSet<uint>(), new HashSet<uint>());
    internal List<RelicSupplyOrder> Orders { get; } = [];
    internal RelicSupplyOrder? BuyNow { get; private set; }
    // Keep the full quote for display and consent. Only the next scrip purchase counts towards the live limit,
    // even when a gil buy-back comes before it: otherwise the run buys the tool and stops on the next read.
    internal IEnumerable<RelicSupplyOrder> OrdersForLimits
    {
        get
        {
            foreach (var order in Orders)
                if (order.Seals || order.Offer.Gil) yield return order;
            if (nextScrips != null) yield return nextScrips;
        }
    }
    private RelicSupplyOrder? nextScrips;
    internal bool Buying(uint item) => Orders.Any(o => o.Offer.Item == item);
    internal int? Funds(uint currency) => reading.Currencies.TryGetValue(currency, out var value) ? value : null;
    internal ResplendentWork? Batch { get; private set; }
    internal uint Learn { get; private set; }
    private string? blocked;

    private void Add(RelicPurchase offer, int count, bool now = true)
    {
        if (count <= 0) return;
        var order = new RelicSupplyOrder(offer, count);
        Orders.Add(order);
        if (!now) return;
        BuyNow ??= order with { Count = order.Batch };
        if (!order.Seals && !offer.Gil) nextScrips ??= order with { Count = order.Batch };
    }

    internal Dictionary<uint, int> FromStock { get; } = [];

    private void Material(RelicLine line, uint item, int count)
    {
        var available = reading.Held.GetValueOrDefault(item);
        if (available > 0) FromStock[item] = Math.Min(available, count);
        var shortfall = count - available;
        if (shortfall <= 0) return;
        var match = line.Supplies.SingleOrDefault(p => p.Item == item && (p.Company == 0 || p.Company == account.Company));
        if (match == null)
            blocked ??= L("Check your Grand Company and the material prices at the exchange.");
        else Add(match, shortfall);
    }

    internal string? Problem(bool produce, int scripLimit, long scripSpent, RelicGilLimits gil, long gilSpent, long sealSpent)
    {
        if (blocked != null) return blocked;
        foreach (var order in Orders)
        {
            var offer = order.Offer;
            if (offer.Gil)
            {
                if (!account.BuyBack || offer.Shop != LegacyRows.Recovery || offer.Cost != 1000
                    || !reading.Completed.Contains(offer.RequiredQuest)
                    || offer.Achievement != 0 && account.Achievements?.Contains(offer.Achievement) != true)
                    return L("Check whether you can buy back this tool at the Calamity Salvager.");
                if (offer.Problem(reading.Currencies.TryGetValue(1, out var gold) ? gold : null, gil.Current,
                    gilSpent, gil.Security, gil.UnitCap) is { } why) return why;
                continue;
            }
            if (!produce) return L("Bring the materials yourself or turn on making missing items.");
            if (order.Seals && (account.Company != offer.Company || account.Rank < offer.Rank))
                return L("Reach Second Lieutenant in your Grand Company or bring the materials yourself.");
        }
        foreach (var group in OrdersForLimits.Where(o => !o.Offer.Gil).GroupBy(o => o.Offer.Currency))
        {
            var seals = group.First().Seals;
            var cost = group.Sum(o => o.Cost);
            if (!reading.Currencies.TryGetValue(group.Key, out var balance))
                return seals ? L("Wait for your company seals to load.") : L("Wait for your Purple Scrip balance to load.");
            if (balance < cost) return seals ? L($"You need {cost - balance:N0} more company seals.")
                : L($"You need {cost - balance:N0} more Purple Crafters’ Scrips.");
            var extra = cost + (seals ? sealSpent - account.SealLimit : scripSpent - scripLimit);
            if (extra > 0) return seals
                ? L($"Raise “Company seals for relic materials per run” by {extra:N0} to cover this stage.")
                : L($"Raise the Purple Scrip limit for relics by {extra:N0} to cover this purchase.");
        }
        return null;
    }

    internal static RelicStatus Reconcile(RelicLine line, RelicReading reading, RelicRunState? run)
    {
        var work = new LegacyWork(reading);
        var account = work.account;
        var held = reading.Held;
        var missing = new List<RelicReason>();
        var last = line.Stages[^1];
        var earned = reading.CompletedStages?.GetValueOrDefault(line.ClassJob) ?? 0;
        var fullyEarned = earned == line.Stages.Count;
        if (held.GetValueOrDefault(last.Tool) > 0 || fullyEarned && last.Series == RelicSeries.Resplendent)
            return new(null, []);
        if (reading.StoredBases?.Contains(last.Tool) == true)
            return fullyEarned ? new(null, []) : Fetch(last, last.Tool);
        if (!fullyEarned && last.Previous != 0 && held.GetValueOrDefault(last.Previous) == 0
            && reading.StoredBases?.Contains(last.Previous) == true) return Fetch(last, last.Previous);
        var recovery = line.Recovery;
        var shortcut = false;
        if (account.BuyBack && recovery != null && reading.Completed.Contains(recovery.RequiredQuest))
        {
            if (account.Achievements == null)
                return new(null, [new RelicReason.AchievementsUnknown()]) { BaseProblem = L("Open Achievements to load your progress.") };
            shortcut = account.Achievements.Contains(recovery.Achievement);
        }
        if (fullyEarned && !shortcut) return new(null, [new RelicReason.BaseTool(last.Tool, false)]);
        var stage = shortcut ? line.Shortcut! : line.Stages.Count == 2 && earned != 1 && held.GetValueOrDefault(line.Stages[0].Tool) == 0
            ? line.Stages[0] : last;
        var gates = shortcut ? new[] { recovery!.RequiredQuest } : stage.StoryGates;
        foreach (var id in gates)
            if (!reading.Completed.Contains(id)) missing.Add(new RelicReason.StoryQuest(id, reading.Accepted.ContainsKey(id)));
        var noTool = stage.Previous != 0 && held.GetValueOrDefault(stage.Previous) == 0;
        if (noTool && (stage.Number > 1 || reading.StoredBases?.Contains(stage.Previous) == true))
            return Fetch(stage, stage.Previous);
        if (noTool || shortcut)
        {
            var offer = shortcut ? recovery! : line.Base;
            if (!account.BuyBack || !reading.Completed.Contains(offer.RequiredQuest))
            {
                missing.Add(new RelicReason.BaseTool(offer.Item, false));
                work.blocked = L("Bring your starting tool or allow buy-back at the Calamity Salvager.");
            }
            else work.Add(offer, 1);
        }

        var needs = stage.Components.Select(c => c.Missing(held.GetValueOrDefault(c.Item), reading.Collectables,
            c.Barter == null ? 0 : held.GetValueOrDefault(c.Barter.Item))).ToArray();
        foreach (var need in needs.Where(n => n.ToHandIn > 0)) missing.Add(new RelicReason.Component(need));
        var crafts = 0;
        var expert = stage.Series == RelicSeries.Resplendent;
        if (stage.Book != 0 && !account.Books.Contains(stage.Book)
            && (expert || needs.Any(n => n.ToProduce > 0 && n.Component.Recipe != null)))
        {
            work.Learn = line.BookItem;
            if (expert && held.GetValueOrDefault(line.BookItem) == 0)
                work.Add(line.Supplies.Single(p => p.Item == line.BookItem), 1);
            else work.blocked = L("Learn the master recipe book for this class, then continue.");
        }
        else if (expert)
        {
            var batch = work.Batch = ResplendentWork.Plan(stage, held, reading.Collectables, run);
            crafts = batch.Crafts;
            work.Add(line.Supplies.Single(p => p.Shop == LegacyRows.MaterialA), batch.MaterialA, batch.Buy);
        }
        else
        {
            foreach (var need in needs)
            {
                var component = need.Component;
                if (component.Recipe == null && component.Barter == null)
                {
                    work.Material(line, component.Item, component.Quantity);
                    continue;
                }
                if (need.ToHandIn == 0) continue;
                if (component.Recipe is { } recipe)
                {
                    crafts += need.ToProduce;
                    var special = recipe.Ingredients.Single(i => i.ItemId == LegacyRows.Fieldcraft || i.ItemId is >= 10112 and <= 10119);
                    work.Material(line, special.ItemId, special.Amount * need.ToProduce);
                }
                else if (component.Barter?.Extra is { } extra)
                    work.Material(line, extra.Item, (int)extra.Count * need.ToHandIn);
            }
        }
        var scrips = work.Orders.Where(o => !o.Offer.Gil && !o.Seals);
        var purchases = scrips.Where(o => o.Offer.Shop != LegacyRows.MaterialA || o.Offer == work.nextScrips?.Offer);
        foreach (var id in purchases.Select(o => o.Offer.RequiredQuest).Distinct())
            if (id != 0 && !reading.Completed.Contains(id) && !gates.Contains(id))
                missing.Add(new RelicReason.StoryQuest(id, reading.Accepted.ContainsKey(id)));
        var cost = scrips.Sum(o => o.Cost);
        return new(new(stage, noTool, needs, crafts, checked((int)cost)), missing)
        {
            Work = work,
            CheckStorage = reading.StorageUnknown,
        };

        RelicStatus Fetch(RelicStage next, uint item)
        {
            missing.Add(reading.StoredBases?.Contains(item) == true
                ? new RelicReason.StoredTool(item) : new RelicReason.PreviousTool(item));
            work.blocked = L("Move the tool from your retainer or saddlebag to your bags.");
            return new(new(next, true, [], 0, 0), missing) { Work = work };
        }
    }
}
