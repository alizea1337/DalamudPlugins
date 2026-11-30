using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Game;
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

namespace Provenance.Modules.GrandCompany.Run;

internal sealed partial class CompanyPreparation
{
    /// <summary>Rebuild from live bags after each kind of work, including partial purchases and incidental catches.</summary>
    private void PlanWork()
    {
        if (core.Plans.Catalog == null) return;
        var options = core.Plans.OptionsFor(Catalog) with
        {
            // The order's scrip budget belongs to the player's saved order. This expedition buys from
            // an exchange only with currency in hand and follows the existing gil and bait settings.
            BuyBook = id => Quote(id, 1),
            BuyExchange = Quote,
            ScripBait = id => Quote(id, 1)?.CanBuy == true,
            BaitOnHand = InBags,
        };
        var materials = CompanyMaterials.Build(requests, Catalog, Stock.InBags(), options, id =>
        {
            var stock = CompanyOfficer.Stock(id);
            return (stock.NormalQuality, stock.HighQuality, stock.LargestStack);
        }, Unavailable);
        skipped = materials.Skipped;
        var plan = materials.Plan;
        keep = requests.Select(r => r.ItemId).Concat(plan.Lines.Select(l => l.ItemId)).ToHashSet();
        targetCounts.Clear();

        var buys = plan.Lines.Where(l => l.WillBuy && l.Remaining > 0)
            .Select(l => new BookOrder(l.ItemId, core.Plans.BookOffer(l.ItemId)!, l.Remaining)).ToList();
        if (buys.Count > 0)
        {
            foreach (var buy in buys) targetCounts[buy.ItemId] = InBags(buy.ItemId) + buy.Amount;
            Set(Step.Exchange, "Buying supplies at an exchange", TimeSpan.FromMinutes(30));
            exchange.Begin(buys);
            return;
        }
        if (plan.Learn.FirstOrDefault() is { } book)
        {
            reading = book.ItemId;
            readSent = false;
            Set(Step.Learn, "Reading " + Catalog.ItemName(reading), TimeSpan.FromSeconds(20));
            return;
        }

        var purchases = MaterialStops.Purchases(core, plan, Log);
        if (purchases.Count > 0)
        {
            foreach (var p in purchases) targetCounts[p.ItemId] = InBags(p.ItemId) + p.Amount;
            Set(Step.Shop, "Buying materials", TimeSpan.FromMinutes(45));
            shopper.Begin(purchases);
            return;
        }
        if (plan.Lines.FirstOrDefault(l => l.Supply == Supply.Vendor && l.Remaining > 0) is { } noVendor)
        {
            Block(noVendor.ItemId, "no reachable vendor sells it within your price limit.");
            return;
        }

        var hunts = MaterialStops.Hunts(core, plan, out var noSpot);
        if (noSpot is { } missing)
        {
            Block(missing, "there is no reachable hunting spot for the selected combat job.");
            return;
        }
        if (hunts.Count > 0)
        {
            foreach (var h in hunts) targetCounts[h.ItemId] = InBags(h.ItemId) + h.Amount;
            Set(Step.Hunt, "Getting materials from monsters", TimeSpan.FromHours(1));
            hunter.Begin(hunts, core.Config.Combat.ClassJob);
            return;
        }

        var targets = GatherTargets.Build(plan, InBags);
        var work = GatherTargets.ExpandReductions(targets, Catalog, core.Config.Fishing.FishForReduction, reductions);
        if (targets.FirstOrDefault(t => t.Supply == Supply.Reduce &&
                !reductions.Any(kv => kv.Value.ItemId == t.ItemId && !blocked.ContainsKey(kv.Key))) is { ItemId: > 0 } orphan)
        {
            Block(orphan.ItemId, "no usable collectable remains for aetherial reduction.");
            return;
        }
        work.RemoveAll(t => blocked.ContainsKey(t.ItemId));
        fieldWork = work.Where(t => t.Supply != Supply.Fish).ToList();
        if (fieldWork.Count > 0)
        {
            Set(Step.Gather, "Gathering materials", TimeSpan.FromHours(2));
            gatherer.Begin(fieldWork, LeftToGather, () => keep, ReduceNow);
            return;
        }
        fieldWork = work.Where(t => t.Supply == Supply.Fish).ToList();
        if (fieldWork.Count > 0)
        {
            Set(Step.Fish, "Fishing for supplies", TimeSpan.FromHours(2));
            fisher = new Fisher(core, Log, GilLeft, core.Angler);
            fisher.Begin(fieldWork, LeftToGather, () => keep, (_, _) => { }, ReduceNow, reductions.ContainsKey);
            return;
        }

        jobs = plan.CraftSteps.Select(l => new CraftJob(l.Recipe!, l.Crafts, l.Hq)).ToList();
        if (jobs.Count == 0) { End(); return; }
        var (at, place) = PlaceChooser.ForCrafting(core, cosmic: false);
        if (place != null && travel.BeginSpot(place, p => at != CraftAt.Place || p.CraftHere))
        {
            Set(Step.Travel, "Going to the crafting place", TimeSpan.FromMinutes(15));
            return;
        }
        StartCrafting();
    }

    private void StartCrafting()
    {
        if (!PlaceReach.SafeHere() && !core.Config.Places.List.Any(p => p.CraftHere && PlaceReach.IsAt(p)))
        {
            End("Could not reach a safe place to craft.");
            return;
        }
        Set(Step.Craft, "Crafting the requested items", TimeSpan.FromMinutes(10 + 5 * jobs.Sum(j => j.Crafts)));
        crafter.Begin(jobs);
    }

    private string? Unavailable(PlanLine line)
    {
        if (blocked.TryGetValue(line.ItemId, out var why)) return why;
        var name = Catalog.ItemName(line.ItemId);
        switch (line.Supply)
        {
            case Supply.Craft when line.Recipe is { } r:
                if (Raphael.ExecutablePath() == null) return $"{name} needs the crafting solver. Reinstall Provenance to restore it.";
                if (GameState.CurrentJob != r.Job.ClassJobId() && GameState.BestGearset(r.Job.ClassJobId()) < 0)
                    return $"{name} needs a saved {r.Job.Abbreviation()} gearset.";
                break;
            case Supply.Fish when core.Plans.FishProblem(line.ItemId) is { } fish:
                return $"{name}: {fish}.";
            case Supply.Drop when BasicCombo.For(core.Config.Combat.ClassJob) == null || GameState.BestGearset(core.Config.Combat.ClassJob) < 0:
                return $"{name} needs a combat job with a saved gearset in Settings.";
            case Supply.Reduce when !Upkeep.ReductionUnlocked:
                return $"{name} needs aetherial reduction, which this character has yet to unlock.";
        }
        return null;
    }

    private BookPurchase? Quote(uint itemId, int amount)
    {
        if (core.Plans.BookOffer(itemId) is not { } offer) return null;
        var enough = GameState.CurrencyCount(offer.CurrencyItemId) >= (long)amount * offer.Cost;
        return new(enough, enough ? offer.Who : $"Needs {(long)amount * offer.Cost:N0} {offer.CurrencyName} at the exchange");
    }

    private void TickBook()
    {
        if (PlanService.BookLearned(reading, Catalog) == true) { Replan(); return; }
        if (!readSent && !Scene.Busy && !Interact.IsOpen("SelectYesno") && !GameState.InCraftingStance)
        {
            readSent = GameState.UseItem(reading, false);
            if (!readSent) { Block(reading, "the book could not be read."); Replan(); }
        }
    }

    private void BoughtOrHunted(string? problem)
    {
        foreach (var (id, target) in targetCounts)
            if (InBags(id) < target) Block(id, problem ?? "the required amount did not reach your bags.");
        ReleaseWorker();
        Replan();
    }

    private int LeftToGather(GatherTarget t)
    {
        if (!reductions.TryGetValue(t.ItemId, out var result)) return GatherTargets.Left(t, InBags);
        var waiting = reductions.Where(kv => kv.Value.ItemId == result.ItemId).Sum(kv => GameState.Collectables(kv.Key).Count);
        return Math.Max(0, GatherTargets.Left(result, InBags) - waiting);
    }

    private IReadOnlySet<uint> ReduceNow() => reductions.Where(kv => GatherTargets.Left(kv.Value, InBags) > 0)
        .Select(kv => kv.Key).ToHashSet();

    private bool StillInField(GatherTarget t) => LeftToGather(t) > 0 ||
        reductions.TryGetValue(t.ItemId, out var result) && GatherTargets.Left(result, InBags) > 0 && GameState.Collectables(t.ItemId).Count > 0;

    private void EndField(string? problem)
    {
        foreach (var t in fieldWork.Where(StillInField))
            Block(t.ItemId, problem ?? "there is no accessible gathering or fishing spot.");
        ReleaseWorker();
        Replan();
    }

    private void Block(uint id, string why)
    {
        blocked[id] = $"{Catalog.ItemName(id)}: {why}";
        Log(blocked[id], true);
    }
}
