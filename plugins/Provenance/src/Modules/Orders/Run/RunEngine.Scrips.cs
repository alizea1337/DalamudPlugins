using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using ECommons;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;

namespace Provenance.Modules.Orders.Run;

// The order run: books and tomes to learn, buying with scrips, earning scrips with collectables and turning them in.
internal sealed partial class RunEngine
{
    /// <summary>Books and tomes from the bags come before buying and gathering: recipes and legendary nodes need them.</summary>
    private void StartLearning()
    {
        core.Plans.Invalidate();
        // What an exchange sells and the scrips at hand pay for: books and tomes not in the bags, and materials sold
        // for scrips. Buy them first, then read the books. The rest waits for the next round of collectables.
        var books = LearnPlan.Learn.Where(l => l.WillBuy && core.Plans.BuyNow(l.ItemId))
            .Select(l => core.Plans.BookOffer(l.ItemId) is { } offer ? new BookOrder(l.ItemId, offer) : null);
        var materials = LearnPlan.Lines.Where(l => l.Supply == Supply.Exchange && l.WillBuy && core.Plans.BuyNowAmount(l.ItemId) > 0)
            .Select(l => core.Plans.BookOffer(l.ItemId) is { } offer ? new BookOrder(l.ItemId, offer, Math.Min(l.Remaining, core.Plans.BuyNowAmount(l.ItemId))) : null);
        var buy = books.Concat(materials).OfType<BookOrder>().ToList();
        if (buy.Count > 0)
        {
            Stage = RunStage.Learn;
            Headline = "Buying at the scrip exchange";
            buyingBooks = true;
            learnDeadline = default;
            Books.Begin(buy);
            Add($"Buying with scrips first: {string.Join(", ", buy.Select(b => (b.Amount > 1 ? $"{b.Amount:N0}× " : "") + core.Plans.Catalog!.ItemName(b.ItemId)))}.", false);
            return;
        }
        ReadBooks();
    }

    private void ReadBooks()
    {
        buyingBooks = false;
        toLearn.Clear();
        foreach (var l in LearnPlan.Learn.Where(l => GameState.BagCount(l.ItemId) > 0)) toLearn.Enqueue(l.ItemId);
        if (toLearn.Count == 0) { StartAfterLearning(); return; }
        Stage = RunStage.Learn;
        Headline = "Learning";
        learnDeadline = default;
        Add($"Reading {toLearn.Count} {(toLearn.Count == 1 ? "book" : "books")} first.", false);
    }

    private void StartAfterLearning()
    {
        if (bookStop) AfterBookStop();
        else StartVendors();
    }

    /// <summary>The plan whose books are bought and read now: the order's during a book stop, else the active one.</summary>
    private Plan LearnPlan => bookStop ? core.Plans.Plan : ActivePlan;

    /// <summary>Books and materials from scrip exchanges that the scrips at hand pay for now (some at least).</summary>
    private int ScripBuysNow()
    {
        var plan = core.Plans.Plan;
        return plan.Learn.Count(l => l.Remaining > 0 && l.WillBuy && core.Plans.BuyNow(l.ItemId))
               + plan.Lines.Count(l => l.Supply == Supply.Exchange && l.WillBuy && core.Plans.BuyNowAmount(l.ItemId) > 0);
    }

    /// <summary>What's still to buy with scrips: books not learned, and materials still missing (counted one by one).</summary>
    private int ScripBuysLeft()
    {
        var plan = core.Plans.Plan;
        return plan.Learn.Count(l => l.Remaining > 0) + plan.Lines.Where(l => l.Supply == Supply.Exchange && l.Remaining > 0).Sum(l => l.Remaining);
    }

    private void BeginBookStop()
    {
        bookStop = true;
        booksBeforeStop = ScripBuysLeft();
        Add("Buying what your scrips pay for now, before earning more.", false);
        StartLearning();
    }

    /// <summary>The books are bought and read: earn more scrips for the rest, or go on with the order.</summary>
    private void AfterBookStop()
    {
        bookStop = false;
        scripPhase = false;
        var progress = ScripBuysLeft() < booksBeforeStop;
        core.Plans.Rebuild();
        if (core.Plans.ScripTasks.Count > 0)
        {
            if (progress) scripRounds = 0;
            scripPhase = true;
            LogScripRound($"{core.Plans.PurchasesForLater} more to buy with scrips: ");
        }
        else Add("Bought with scrips; on to the order.", false);
        StartRetainers();
    }

    /// <summary>Bait the fisher may wait for the run to buy at a scrip exchange instead of falling back to Versatile Lure.</summary>
    private bool CanRestock(uint bait) => restocks.GetValueOrDefault(bait) < MaxRestocks && core.Plans.CanBuyWithScrips(bait);

    /// <summary>
    /// The fisher ran out of bait only a scrip exchange sells. The plan, rebuilt from the bags, wants it again (for
    /// the catches still to come, with the spare): earn scrips first when short, buy it with the rest of what the
    /// exchange still owes the order, then on with the order. The same rounds as before the order started.
    /// </summary>
    private void RestockAtExchange(uint bait)
    {
        restocks[bait] = restocks.GetValueOrDefault(bait) + 1;
        Gather.Pause();
        Gather.Stop();
        StopFisher();
        core.Plans.Rebuild();
        scripPhase = core.Plans.ScripTasks.Count > 0;
        bookStop = false;
        Add($"Out of {ItemName(bait)}: {(scripPhase ? "earning scrips, then buying more" : "buying more")} at the scrip exchange.", false);
        if (scripPhase && ScripBuysNow() > 0) { BeginBookStop(); return; }
        if (scripPhase) LogScripRound("Earning scrips first: ");
        StartRetainers();
    }

    private void LogScripRound(string lead)
        => Add(lead + string.Join(", ", core.Plans.ScripTasks.Select(t =>
            $"{t.Count}× {core.Plans.Catalog!.ItemName(t.Option.ItemId)} for about {t.Expected:N0} {core.Plans.Catalog!.ItemNamePlural(t.Option.Currency)}")) + ".", false);

    /// <summary>More of each scrip collectable the bags still hold every ingredient for (at most 20).</summary>
    private List<CraftJob> ExtraCollectables()
    {
        var catalog = core.Plans.Catalog!;
        var jobs = new List<CraftJob>();
        foreach (var task in core.Plans.ScripTasks.Where(t => t.Option.Crafted))
        {
            if (catalog.RecipesFor(task.Option.ItemId).FirstOrDefault() is not { } recipe) continue;
            var more = recipe.Ingredients.Min(i => GameState.BagCount(i.ItemId) / Math.Max(1, i.Amount));
            if (more > 0) jobs.Add(new CraftJob(recipe, Math.Min(20, more), false, task.Option.HighCollectability * 10));
        }
        return jobs;
    }

    /// <summary>Collectables made: take them to an appraiser.</summary>
    private void StartTurnIn()
    {
        CancelNodeTrip();
        Gather.Pause();
        Gather.Stop();
        StopFisher();
        Stage = RunStage.TurnIn;
        placeTried = false; // the next round's crafting goes back to a crafting place
        Headline = "Turning in collectables";
        TurnIn.Begin(core.Plans.ScripTasks.Select(t => t.Option.ItemId));
        Add("Collectables done; turning them in for scrips.", false);
    }

    /// <summary>Scrips earned: plan again; earn more if still short (up to three rounds), else on to the order.</summary>
    private void AfterTurnIn()
    {
        if (TurnIn.TurnedIn == 0)
        {
            // Another round would end the same way: say why and stop.
            Stop(TurnIn.Problem ?? "The appraiser took none of the collectables.", true, now: true);
            return;
        }
        scripPhase = false;
        core.Plans.Rebuild();
        ResetForNextPlan();
        extrasCrafted = false;
        if (core.Plans.ScripTasks.Count > 0)
        {
            // Rounds that buy no book in between go nowhere; a batch of books that needs several rounds is fine.
            if (++scripRounds >= 3) { Stop("Still short of scrips after three rounds of collectables without buying anything with them; the plan says how many are missing.", true, now: true); return; }
            if (ScripBuysNow() > 0) { BeginBookStop(); return; }
            scripPhase = true;
            Add("Still short of scrips; another round of collectables.", true);
        }
        else Add("Scrips earned; on to the order.", false);
        StartRetainers();
    }

    /// <summary>Clears what one plan's stages left behind before the next plan starts.</summary>
    private void ResetForNextPlan()
    {
        consumed.Clear();
        craftingBetween = false;
        yielding = false;
        NextWindow = null;
        Targets = Array.Empty<GatherTarget>();
        craftQueueBuilt = false;
        tripSpot = null;
        cleaning = false;
        ResetWorkers();
        Crafter.Begin(Array.Empty<CraftJob>());
    }

    /// <summary>Uses each book or tome from the bags and waits until the game counts it as learned.</summary>
    private unsafe void TickLearning()
    {
        if (buyingBooks)
        {
            Detail = Books.Status;
            if (Books.Failure is { } why) { Stop(why, true, now: true); return; }
            if (Phase == RunPhase.Stopping) { Stop(pendingStop ?? "Stopped.", pendingStopProblem, now: true); return; }
            if (!Books.Finished) return; // a pause waits until the books are bought
            core.Plans.Invalidate();
            ReadBooks();
            return;
        }
        if (Phase is RunPhase.Pausing) { Phase = RunPhase.Paused; Headline = "Paused"; return; }
        if (Phase != RunPhase.Running) return;
        if (!toLearn.TryPeek(out var item)) { core.Plans.Invalidate(); StartAfterLearning(); return; }
        var name = core.Plans.Catalog!.ItemName(item);
        Headline = "Learning";
        Detail = "Reading " + name;

        if (Learned(item))
        {
            Add($"Learned {name}.", false);
            toLearn.Dequeue();
            learnDeadline = default;
            core.Plans.Invalidate();
            return;
        }
        // Reading a book asks nothing (the game only says what was learned). A Yes/No that is up is someone else's: it is
        // left alone, nothing is used meanwhile, and the same deadline as the reading ends the wait.
        if (Interact.Ready("SelectYesno") != null)
        {
            if (learnDeadline == default) learnDeadline = DateTime.UtcNow.AddSeconds(12);
            else if (DateTime.UtcNow > learnDeadline) Stop($"Couldn't read {name}: {Questions.NotOursReason}.", true);
            return;
        }
        if (learnDeadline == default)
        {
            if (GameState.InCraftingStance || Services.Condition[ConditionFlag.Gathering]) return;
            learnDeadline = DateTime.UtcNow.AddSeconds(12);
            GameState.UseItem(item, false);
            return;
        }
        if (DateTime.UtcNow > learnDeadline) Stop($"Couldn't read {name}. Use it from your bags yourself, then start again.", true);
    }

    /// <summary>Master books by their recipe book flag, folklore tomes by the item's learned state.</summary>
    private bool Learned(uint item)
    {
        var book = core.Plans.Catalog!.MasterBooks.FirstOrDefault(b => b.ItemId == item);
        return book != null ? PlanService.IsBookLearned(book.Id) : ItemUnlocks.IsLearned(item);
    }
}
