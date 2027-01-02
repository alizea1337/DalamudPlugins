using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.Workers;
using Provenance.Core.Workers.Combat;
using Provenance.Core.Workers.Fishing;
using Provenance.Core.Workers.Gathering;
using Provenance.Modules.GrandCompany.Game;
using Provenance.Modules.GrandCompany.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.GrandCompany.Run;

internal sealed partial class CompanyPreparation
{
    /// <summary>Rebuild from live bags after each kind of work, including partial purchases and incidental catches.</summary>
    private void PlanWork()
    {
        if (core.Plans.Catalog == null || Stock.InBagsLessReserved(core.Config) is not { } bags)
        {
            if (DateTime.UtcNow >= deadline) End(L("Could not read the supplies for the next step."), review: true);
            return;
        }
        foreach (var id in bags.Keys.Where(id => !reserved.ContainsKey(id) && CompanyOfficer.IsEquipment(id)).ToArray())
            bags[id] = Usable(id);
        var options = core.Plans.OptionsFor(Catalog) with
        {
            // The order's scrip budget belongs to the player's saved order. This expedition buys from
            // an exchange only with currency in hand and follows the existing gil and bait settings.
            BuyBook = id => Quote(id, 1),
            BuyExchange = Quote,
            BaitOnHand = InBags,
        };
        options = baitRestocks.ForPlan(options, id => core.Plans.BookOffer(id) is { } offer ? (Affordable(offer), offer.Who) : null, InBags);
        var handInStock = reserved.Keys.ToDictionary(id => id, CompanyOfficer.Stock);
        var materials = CompanyMaterials.Build(requests, Catalog, bags, options, id => handInStock[id], Unavailable);
        int HuntBaseline(uint id) => handInStock.TryGetValue(id, out var stock)
            ? stock.NormalQuality + stock.HighQuality : bags.GetValueOrDefault(id);
        skipped = materials.Skipped;
        var plan = materials.Plan;
        keep = requests.Select(r => r.ItemId).Concat(plan.Lines.Select(l => l.ItemId)).ToHashSet();
        targetCounts.Clear();
        bool InHighQuality(PlanLine l) => l.Hq && !materials.NormalTargets.Contains(l.ItemId);
        if (plan.CraftSteps.FirstOrDefault(l => l.Crafts > 0 && Requested(l.ItemId) && HeldBack(l.ItemId, InHighQuality(l))) != null) return;

        var buys = plan.Lines.Where(l => l.WillBuy).Select(l =>
        {
            var offer = core.Plans.BookOffer(l.ItemId)!;
            var amount = CompanyBaitRestocks.IsExchangeBait(l)
                ? baitRestocks.ToBuy(l.ItemId, l.Remaining, InBags(l.ItemId), Affordable(offer))
                : l.Remaining;
            return new BookOrder(l.ItemId, offer, amount);
        }).Where(b => b.Amount > 0).ToList();
        buys = sourceRetries.Select(buys, b => b.ItemId);
        if (buys.Count > 0)
        {
            foreach (var buy in buys)
                targetCounts[buy.ItemId] = Usable(buy.ItemId) + (CompanyBaitRestocks.IsExchangeBait(plan[buy.ItemId]!) ? 1 : buy.Amount);
            Set(Step.Exchange, L("Buying supplies at an exchange"), TimeSpan.FromMinutes(30));
            exchange.Begin(buys);
            return;
        }
        baitRestocks.FinishRequest();
        if (plan.Learn.FirstOrDefault() is { } book)
        {
            reading = book.ItemId;
            reader.Reset();
            Set(Step.Learn, L($"Reading {Catalog.ItemName(reading)}"), LearnBackstop);
            return;
        }

        if (plan.Lines.FirstOrDefault(l => l.Supply == Supply.Vendor && l.Remaining > 0 && HeldBack(l.ItemId)) != null) return;
        var purchases = sourceRetries.Select(MaterialStops.Purchases(core, plan, Log, shopper.TurnedAway), p => p.ItemId);
        if (purchases.Count > 0)
        {
            foreach (var p in purchases) targetCounts[p.ItemId] = Usable(p.ItemId) + p.Amount;
            Set(Step.Shop, L("Buying materials"), TimeSpan.FromMinutes(45));
            shopper.Begin(purchases);
            return;
        }
        if (plan.Lines.FirstOrDefault(l => l.Supply == Supply.Vendor && l.Remaining > 0) is { } noVendor)
        {
            Block(noVendor.ItemId, L("no reachable vendor sells it within your price limit."));
            return;
        }

        var hunts = sourceRetries.Select(MaterialStops.Hunts(core, plan, HuntBaseline, out var noSpot), h => h.ItemId);
        if (noSpot is { } missing)
        {
            Block(missing, L("there is no reachable hunting spot for the selected combat job."));
            return;
        }
        if (hunts.Count > 0)
        {
            foreach (var h in hunts) targetCounts[h.ItemId] = h.Goal.Target;
            Set(Step.Hunt, L("Getting materials from monsters"), TimeSpan.FromHours(1));
            hunter.Begin(hunts, core.Config.Combat.ClassJob);
            return;
        }

        var targets = GatherTargets.Build(plan, InBags);
        var work = GatherTargets.ExpandReductions(targets, Catalog, core.Config.Fishing.FishForReduction, reductions, NeededCollectables());
        if (targets.FirstOrDefault(t => t.Supply == Supply.Reduce &&
                !reductions.Any(kv => kv.Value.ItemId == t.ItemId && !blocked.ContainsKey(kv.Key))) is { ItemId: > 0 } orphan)
        {
            Block(orphan.ItemId, L("no usable collectable remains for aetherial reduction."));
            return;
        }
        work.RemoveAll(t => blocked.ContainsKey(t.ItemId));
        fieldWork = sourceRetries.Select(work.Where(t => t.Supply != Supply.Fish).ToList(), t => t.ItemId);
        if (fieldWork.Count > 0)
        {
            RememberGatherGoals();
            Set(Step.Gather, L("Gathering materials"), TimeSpan.FromHours(2));
            gatherer.Begin(fieldWork, LeftToGather, NeededCollectables, ReduceNow);
            return;
        }
        fieldWork = sourceRetries.Select(work.Where(t => t.Supply == Supply.Fish).ToList(), t => t.ItemId);
        if (fieldWork.Count > 0)
        {
            RememberGatherGoals();
            Set(Step.Fish, L("Fishing for supplies"), TimeSpan.FromHours(2));
            fisher = new Fisher(core, Log, GilLeft, core.Angler, automaticReduction: false, spending: spending);
            fisher.Begin(fieldWork, LeftToGather, NeededCollectables, (_, _) => { }, ReduceNow, IsReductionSource,
                id => core.Plans.BookOffer(id) is { } offer && baitRestocks.CanRequest(id, Affordable(offer)));
            return;
        }

        var consumables = core.Config.Consumables;
        var useConsumables = !keep.Contains(consumables.CraftFood.ItemId) && !keep.Contains(consumables.CraftMedicine.ItemId);
        jobs = plan.CraftSteps.Select(l => new CraftJob(l.Recipe!, l.Crafts, InHighQuality(l),
            UseConsumables: useConsumables)).ToList();
        if (jobs.Count == 0) { End(); return; }
        var (at, place) = PlaceChooser.ForCrafting(core, cosmic: false);
        if (place != null && travel.BeginSpot(place, p => at != CraftAt.Place || p.CraftHere))
        {
            Set(Step.Travel, L("Going to the crafting place"), TimeSpan.FromMinutes(15));
            return;
        }
        StartCrafting();
    }

    private void StartCrafting()
    {
        if (!PlaceReach.SafeHere() && !core.Config.Places.List.Any(p => p.CraftHere && PlaceReach.IsAt(core, p)))
        {
            End(L("Could not reach a safe place to craft."));
            return;
        }
        Set(Step.Craft, L("Crafting the requested items"), TimeSpan.FromMinutes(10 + 5 * jobs.Sum(j => j.Crafts)));
        crafter.Begin(jobs);
    }

    private string? Unavailable(PlanLine line)
    {
        if (blocked.TryGetValue(line.ItemId, out var why)) return why;
        var name = Catalog.ItemName(line.ItemId);
        switch (line.Supply)
        {
            case Supply.Craft when line.Recipe is { } r:
                if (Raphael.ExecutablePath() == null) return L($"{name} needs the crafting solver. Reinstall Provenance to restore it.");
                if (GameState.CurrentJob != r.Job.ClassJobId() && GameState.BestGearset(r.Job.ClassJobId()) < 0)
                    return L($"{name} needs a saved {r.Job.Abbreviation()} gearset.");
                break;
            case Supply.Fish when core.Plans.FishProblem(line.ItemId) is { } fish:
                return $"{name}: {fish}.";
            case Supply.Drop when BasicCombo.For(core.Config.Combat.ClassJob) == null || GameState.BestGearset(core.Config.Combat.ClassJob) < 0:
                return L($"{name} needs a combat job with a saved gearset in Settings.");
            case Supply.Reduce when !Upkeep.ReductionUnlocked:
                return L($"{name} needs aetherial reduction, which this character has yet to unlock.");
        }
        return null;
    }

    private BookPurchase? Quote(uint itemId, int amount)
    {
        if (core.Plans.BookOffer(itemId) is not { } offer) return null;
        var enough = GameState.CurrencyCount(offer.CurrencyItemId) >= (long)amount * offer.Cost;
        return new(enough, enough ? offer.Who : L($"Needs {(long)amount * offer.Cost:N0} {offer.CurrencyName} at the exchange"));
    }

    private static int Affordable(ExchangeOffer offer) =>
        offer.Cost > 0 ? GameState.CurrencyCount(offer.CurrencyItemId) / offer.Cost : 0;

    /// <summary>Above the reader's own limit, so the reader gives the reason, not the step's timeout.</summary>
    private static readonly TimeSpan LearnBackstop = BookReading.Limit + TimeSpan.FromSeconds(10);

    private void TickBook()
    {
        // The step's limit is only a backstop behind the reader's own: a scene skips this tick, and the reader starts the
        // book afresh after such a gap, so the limit moves on with every tick the reader gets.
        deadline = DateTime.UtcNow + LearnBackstop;
        var read = reader.Tick(reading, PlanService.BookLearned(reading, Catalog) == true);
        if (read.Step == BookStep.Learned) Replan();
        else if (read.Step == BookStep.Failed) { Block(reading, L($"the book could not be read: {read.Why}.")); Replan(); }
    }

    private void BoughtOrHunted(string? problem)
    {
        CompleteBatch(targetCounts.Count, [], problem ?? L("the required amount did not reach your bags."));
    }

    private IReadOnlySet<uint> NeededCollectables()
    {
        protectedCollectables.Clear();
        protectedCollectables.UnionWith(keep);
        CollectableProtection.AddOrder(protectedCollectables, core.Config.Order, core.Plans.Plan, core.Plans.ScripTasks);
        return protectedCollectables;
    }

    private bool IsReductionSource(uint id) => reductions.ContainsKey(id) && !NeededCollectables().Contains(id);

    private int LeftToGather(GatherTarget t)
    {
        if (!reductions.TryGetValue(t.ItemId, out var result)) return GatherTargets.Left(t, InBags);
        var needed = NeededCollectables();
        if (needed.Contains(t.ItemId)) return 0;
        var waiting = reductions.Where(kv => kv.Value.ItemId == result.ItemId && !needed.Contains(kv.Key)).Sum(kv => GameState.Collectables(kv.Key).Count);
        return Math.Max(0, GatherTargets.Left(result, InBags) - waiting);
    }

    private IReadOnlySet<uint> ReduceNow()
    {
        var needed = NeededCollectables();
        return reductions.Where(kv => !needed.Contains(kv.Key) && GatherTargets.Left(kv.Value, InBags) > 0)
            .Select(kv => kv.Key).ToHashSet();
    }

    private bool StillInField(GatherTarget t) => LeftToGather(t) > 0 ||
        reductions.TryGetValue(t.ItemId, out var result) && !NeededCollectables().Contains(t.ItemId) &&
        GatherTargets.Left(result, InBags) > 0 && GameState.Collectables(t.ItemId).Count > 0;

    /// <summary>Copies in the bags this run may plan with: never the ones reserved for another activity.</summary>
    private int Usable(uint id) => ItemReservations.Free(Counted(id), core.Reservations.Current.HeldAnyQuality(id));

    private int Counted(uint id)
    {
        if (!reserved.ContainsKey(id))
        {
            if (!CompanyOfficer.IsEquipment(id)) return InBags(id);
            var gear = CompanyOfficer.Stock(id);
            return gear.Ingredients(false) + gear.Ingredients(true);
        }
        var stock = CompanyOfficer.Stock(id);
        return stock.NormalQuality + stock.HighQuality;
    }

    private int SpareIngredient(uint id, bool hq)
    {
        if (!reserved.TryGetValue(id, out var amount))
            // Stock scans the actual slots, including a piece temporarily locked by the recipe picker.
            return CompanyOfficer.IsEquipment(id) ? CompanyOfficer.Stock(id).Ingredients(hq) : GameState.BagCount(id, hq);
        var actual = GameState.BagCount(id, hq);
        var stock = CompanyOfficer.Stock(id);
        // The recipe window chooses by quality, so it cannot distinguish a protected copy of the same quality.
        if (actual > (hq ? stock.HighQuality : stock.NormalQuality)) return 0;
        var spare = CompanyMaterials.Spare(stock, amount, requests.Any(r => r.ItemId == id && r.JobId is >= 8 and <= 15));
        return hq ? spare.Hq : spare.Nq;
    }

    private void RememberGatherGoals()
    {
        foreach (var t in fieldWork.Where(t => !reductions.ContainsKey(t.ItemId)))
            targetCounts[t.ItemId] = Usable(t.ItemId) + t.Remaining;
    }

    private void EndField(string? problem)
    {
        CompleteBatch(fieldWork.Count, fieldWork.Where(StillInField).Select(t => t.ItemId).ToHashSet(),
            problem ?? L("there is no accessible gathering or fishing spot."));
    }

    private void ReelIn(string? problem)
    {
        fieldProblem = problem;
        fisher!.Stop();
        Set(Step.ReelIn, L("Putting the fishing rod away"), TimeSpan.FromMinutes(2));
    }

    private void CompleteBatch(int batchSize, HashSet<uint> unfinished, string problem)
    {
        foreach (var (id, expected) in targetCounts)
        {
            if (blocked.ContainsKey(id)) continue;
            if (Usable(id) < expected)
            {
                if (step != Step.Shop || !HeldBack(id)) unfinished.Add(id);
            }
            else if (reserved.TryGetValue(id, out var amount) && CompanyOfficer.HandInQuantity(id) < amount)
                Block(id, L("the new supplies arrived in separate stacks. Put the required quantity in one stack of the same quality."));
            if (id == baitRestocks.Pending && InBags(id) > 0) baitRestocks.FinishRequest();
        }
        foreach (var id in unfinished)
            if (!blocked.ContainsKey(id) && sourceRetries.BlockAfterFailure(id, batchSize)) Block(id, problem);
        if (step != Step.Hunt || !hunter.PostDrop) ReleaseWorker();
        Replan();
    }

    private bool Requested(uint id) => reserved.ContainsKey(id) && CompanyOfficer.IsEquipment(id);

    /// <summary>Another one is neither bought nor crafted, and the piece is left out with the reason.</summary>
    // A restart loses the shop receipt. A matching piece is a reason to avoid buying it twice,
    // never permission to take equipment from the Armoury Chest.
    private bool HeldBack(uint id, bool high = false)
    {
        if (!Requested(id))
        {
            if (!shopper.WentToArmoury(id)) return false;
        }
        else
            switch (CompanyPurchases.InChest(id, high).Check(readable: true, boughtGear.Contains(id)))
            {
                case GearPurchase.InGearset: Block(id, GearsetReason); return true;
                case GearPurchase.Buy: return false;
            }
        inArmoury.Add(id);
        blocked[id] = ArmouryMessage([id]);
        Log($"item {id}: in Armoury Chest, no further one is bought or crafted", true);
        return true;
    }

    private static string GearsetReason => L("one of your gearsets holds the same piece, so another one can't be handed in. Take it out of the gearset, then start again.");

    private void Block(uint id, string why)
    {
        blocked[id] = $"{Catalog.ItemName(id)}: {why}";
        Log(blocked[id], true);
    }
}
