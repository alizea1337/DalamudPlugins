using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using ECommons;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Scrips;
using Provenance.Core.Workers;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: books and tomes to learn, buying with scrips, earning scrips with collectables and turning them in.
internal sealed partial class RunEngine
{
    /// <summary>Books and tomes from the bags come before buying and gathering: recipes and legendary nodes need them.</summary>
    private void StartLearning()
    {
        Stage = RunStage.Learn;
        if (!LogMaterialsReady()) return;
        plans.Invalidate();
        TakeAmounts();
        // What an exchange sells and the scrips at hand pay for: books and tomes not in the bags, and materials sold
        // for scrips. Buy them first, then read the books. The rest waits for the next round of collectables.
        var books = LearnPlan.Learn.Where(l => l.WillBuy && plans.BuyNow(l.ItemId))
            .Select(l => plans.BookOffer(l.ItemId) is { } offer ? new BookOrder(l.ItemId, offer) : null);
        var materials = LearnPlan.Lines.Where(l => l.Supply == Supply.Exchange && l.WillBuy && plans.BuyNowAmount(l.ItemId) > 0)
            .Select(l => plans.BookOffer(l.ItemId) is { } offer ? new BookOrder(l.ItemId, offer, Math.Min(l.Remaining, plans.BuyNowAmount(l.ItemId))) : null);
        // In the order the exchanges sell them, so the list in the log is the order they are bought in.
        var buy = BookBuyer.InBuyingOrder(books.Concat(materials).OfType<BookOrder>());
        if (buy.Count > 0)
        {
            Headline = L("Buying at the scrip exchange");
            buyingBooks = true;
            reading.Reset();
            Books.Begin(buy);
            var buyList = string.Join(", ", buy.Select(b => (b.Amount > 1 ? $"{b.Amount:N0}× " : "") + plans.Catalog!.ItemName(b.ItemId)));
            Add(L($"Buying with scrips first: {buyList}."), false);
            return;
        }
        ReadBooks();
    }

    private void ReadBooks()
    {
        buyingBooks = false;
        toLearn.Clear();
        foreach (var l in LearnPlan.Learn.Where(l => GameState.BagCount(l.ItemId) > 0)) toLearn.Enqueue(l.ItemId);
        // A purchase paused at its receipt reaches this point only after resuming with readable bags.
        if (toLearn.Count == 0) { if (Phase == RunPhase.Running) StartAfterLearning(); return; }
        Headline = L("Learning");
        reading.Reset();
        Add(toLearn.Count == 1 ? L($"Reading {toLearn.Count} book first.") : L($"Reading {toLearn.Count} books first."), false);
    }

    private void StartAfterLearning()
    {
        if (bookStop) AfterBookStop();
        else StartVendors();
    }

    /// <summary>The plan whose books are bought and read now: the order's during a book stop, else the active one.</summary>
    private Plan LearnPlan => bookStop ? plans.Plan : ActivePlan;

    /// <summary>Books and materials from scrip exchanges that the scrips at hand pay for now (some at least).</summary>
    private int ScripBuysNow()
    {
        var plan = plans.Plan;
        return plan.Learn.Count(l => l.Remaining > 0 && l.WillBuy && plans.BuyNow(l.ItemId))
               + plan.Lines.Count(l => l.Supply == Supply.Exchange && l.WillBuy && plans.BuyNowAmount(l.ItemId) > 0);
    }

    /// <summary>What's still to buy with scrips: books not learned, and materials still missing (counted one by one).</summary>
    private int ScripBuysLeft()
    {
        var plan = plans.Plan;
        return plan.Learn.Count(l => l.Remaining > 0) + plan.Lines.Where(l => l.Supply == Supply.Exchange && l.Remaining > 0).Sum(l => l.Remaining);
    }

    private void BeginBookStop()
    {
        bookStop = true;
        booksBeforeStop = ScripBuysLeft();
        Add(L("Buying what your scrips pay for now, before earning more."), false);
        StartLearning();
    }

    /// <summary>The books are bought and read: earn more scrips for the rest, or go on with the order.</summary>
    private void AfterBookStop()
    {
        var earning = plans.ScripPools;
        bookStop = false;
        scripPhase = false;
        if (!LogMaterialsReady(afterRetainers: false)) return;
        RecountScrips(booksBeforeStop);
        if (TurnInDropped(earning)) return;
        if (plans.ScripTasks.Count > 0)
        {
            scripPhase = true;
            Add(L($"{plans.PurchasesForLater} more to buy with scrips: {ScripTaskList()}."), false);
        }
        else Add(L("Bought with scrips; on to the order."), false);
        StartRetainers();
    }

    // Both a normal book stop and a settings change at its pause point must credit the purchase.
    private void RecountScrips(int? before)
    {
        // A directly ordered exchange item may be "make more". Credit this purchase, not the starting stack.
        if (!hosted) plans.StockAtRunStart = stockAtRunStart;
        scripRounds = ScripRoundEnd.AfterPurchases(scripRounds, before, plans.RebuildCountingScripsAgain, ScripBuysLeft);
    }

    /// <summary>Bait the fisher may wait for the run to buy at a scrip exchange instead of falling back to Versatile Lure.</summary>
    private bool CanRestock(uint bait) => restocks.GetValueOrDefault(bait) < MaxRestocks && plans.CanBuyWithScrips(bait);

    /// <summary>
    /// The fisher ran out of bait only a scrip exchange sells. The plan, rebuilt from the bags, wants it again (for
    /// the catches still to come, with the spare): earn scrips first when short, buy it with the rest of what the
    /// exchange still owes the order, then on with the order. The same rounds as before the order started.
    /// </summary>
    private void RestockAtExchange(uint bait)
    {
        var earning = scripPhase ? plans.ScripPools : Array.Empty<ScripPool>();
        restocks[bait] = restocks.GetValueOrDefault(bait) + 1;
        Gather.Pause();
        Gather.Stop();
        StopFisher();
        // This is a mid-order replan, not a fresh order. Keep the original stock baseline, as on Resume.
        if (!hosted) plans.StockAtRunStart = stockAtRunStart;
        if (!LogMaterialsReady()) return;
        plans.RebuildCountingScripsAgain();
        ResetForNextPlan();
        scripPhase = plans.ScripTasks.Count > 0;
        bookStop = false;
        if (TurnInDropped(earning)) return;
        Add(scripPhase ? L($"Out of {ItemName(bait)}: earning scrips, then buying more at the scrip exchange.") : L($"Out of {ItemName(bait)}: buying more at the scrip exchange."), false);
        if (scripPhase && ScripBuysNow() > 0) { BeginBookStop(); return; }
        if (scripPhase) Add(L($"Earning scrips first: {ScripTaskList()}."), false);
        StartRetainers();
    }

    /// <summary>The run's scrip round in the log; the lead texts are the engine's English ones, shown in the language in use.</summary>
    private void LogScripRound(string lead)
        => Add(lead == "Earning scrips first: " ? L($"Earning scrips first: {ScripTaskList()}.") : $"{lead}{ScripTaskList()}.", false);

    private string ScripTaskList()
        => string.Join(", ", plans.ScripPools.Select(pool =>
        {
            var catalog = plans.Catalog!;
            var scrips = catalog.ItemNamePlural(pool.Currency);
            if (pool.Kinds.Count > 1)
            {
                // "A (MIN, timed), B (BTN)": the round gathers whichever it can, so each kind with its job.
                var kinds = string.Join(", ", pool.Kinds.Select(k =>
                {
                    var job = Core.Logic.Character.ClassJobs.Abbreviation(k.Option.ClassJobId);
                    var timed = plans.ScripPlan[k.Option.ItemId]?.Supply == Supply.GatherTimed;
                    var name = catalog.ItemName(k.Option.ItemId);
                    return k.Count == 0 ? L($"{name} ({k.Held} in your bags)") : timed ? L($"{name} ({job}, timed)") : $"{name} ({job})";
                }));
                return L($"{pool.Missing:N0} {scrips} with any of: {kinds}");
            }
            var t = pool.Kinds[0];
            var only = catalog.ItemName(t.Option.ItemId);
            // Those already in the bags are turned in with the new ones, so the round makes or gathers only the rest.
            return t.Held == 0 ? L($"{t.Count}× {only} for about {t.Expected:N0} {scrips}")
                : t.Count == 0 ? L($"{t.Held}× {only} already in your bags for about {t.Expected:N0} {scrips}")
                : L($"{t.Count}× {only} (plus the {t.Held} in your bags) for about {t.Expected:N0} {scrips}");
        }));

    // ------------------------------------------------------------------ rounds of several kinds

    /// <summary>
    /// The round being gathered, in scrips ("1,240 of 3,722 Purple Gatherers' Scrips", "12× A · 31× B"): a round ends when
    /// the bags pay what was short, not when each kind is in, so items gathered say little. Null outside a gathered round.
    /// </summary>
    public (string Main, string Detail, float Fraction)? ScripRoundProgress()
    {
        if (!Active || !scripPhase || Stage != RunStage.Gather || plans.Catalog is not { } catalog) return null;
        var rounds = plans.ScripPools.Where(p => p.Kinds.Any(k => !k.Option.Crafted && k.Count > 0))
            .Select(p => (ScripPool.Progress(p, ScripBags), catalog.ItemNamePlural(p.Currency))).ToList();
        return rounds.Count == 0 ? null : ScripProgress.Combine(rounds, catalog.ItemName);
    }

    /// <summary>The round an item is one of the kinds of, while the run earns scrips.</summary>
    private ScripPool? PoolOf(uint itemId) => scripPhase ? plans.ScripPools.FirstOrDefault(p => p.Has(itemId)) : null;

    /// <summary>What the bags held of the round's recipe ingredients when its gathering began: extras use only the gain.</summary>
    private readonly Dictionary<uint, int> scripMaterialsAtStart = new();

    /// <summary>The round's collectables in the bags and the free slots, read at most four times a second (every target asks).</summary>
    private (DateTime At, Dictionary<uint, IReadOnlyList<int>>? Bags, int Free) scripLook;

    /// <summary>The round ended because the bags were nearly full of collectables (see <see cref="ScripRoundEnd"/>).</summary>
    private bool extrasCrafted;
    private bool scripCutShort;
    private bool scripYieldForRoom;

    /// <summary>Finish an in-flight synthesis and free space at the appraiser, before building the rest of the round.</summary>
    private bool TryTurnInForCraftRoom()
    {
        if (!scripPhase || !Crafting || ExtractingMateria) return false;
        if (Crafter.Failure is { } failure)
        {
            Stop(failure, true, now: true);
            return true;
        }
        if (!scripYieldForRoom)
        {
            scripLook = default; // Count the latest completed craft, not a snapshot taken before its result.
            if (FullBags.AtStart(Stock.FreeSlots(), MinFreeSlots, plans.ScripPools, ScripBags,
                    GameState.CurrencyCount, PlanService.ScripCap) != FullBagsStart.TurnInFirst) return false;
        }
        switch (FullBags.BeforeCraftTurnIn(Crafter.Finished, Crafter.IsPaused, scripYieldForRoom))
        {
            case CraftRoomStep.Yield:
                scripYieldForRoom = true;
                Crafter.RequestYield();
                return true;
            case CraftRoomStep.Wait:
                return true;
        }
        scripYieldForRoom = false;
        scripCutShort = true;
        turnInFirst = true; // Bypass the slot guard only on the appraiser trip, and check again after it.
        StartTurnIn(why: L("The bags are nearly full of collectables; turning these in first."));
        return true;
    }

    /// <summary>The round's end was said in the log (enough scrips, or the bags full).</summary>
    private bool scripEndSaid;

    /// <summary>The gatherer's item the log last spoke of, so a change of kind is said once.</summary>
    private uint scripKindSaid;

    private IReadOnlyList<int> ScripBags(uint itemId)
    {
        LookAtScripBags();
        return scripLook.Bags!.TryGetValue(itemId, out var list) ? list : Array.Empty<int>();
    }

    private int ScripFreeSlots
    {
        get
        {
            LookAtScripBags();
            return scripLook.Free;
        }
    }

    private void LookAtScripBags()
    {
        var now = DateTime.UtcNow;
        if (scripLook.Bags != null && now - scripLook.At < TimeSpan.FromMilliseconds(250)) return;
        var bags = new Dictionary<uint, IReadOnlyList<int>>();
        foreach (var id in plans.ScripTasks.Select(k => k.Option.ItemId).Distinct())
            bags[id] = plans.CollectablesHeld(id);
        scripLook = (now, bags, Stock.FreeSlots());
    }

    /// <summary>A round's gathering begins: what the bags hold now that it must not count, and nothing said yet.</summary>
    private void BeginScripGathering()
    {
        scripLook = default;
        scripEndSaid = false;
        scripKindSaid = 0;
        scripMaterialsAtStart.Clear();
        if (!scripPhase) return;
        foreach (var task in plans.ScripTasks.Where(t => t.Option.Crafted))
            if (plans.Catalog!.RecipesFor(task.Option.ItemId).FirstOrDefault() is { } recipe)
                foreach (var i in recipe.Ingredients)
                    scripMaterialsAtStart[i.ItemId] = GameState.BagCount(i.ItemId);
        plans.ScripStock.Begin(plans.ScripTasks, core.Config.Stock.Inventory, GameState.Collectables);
    }

    /// <summary>
    /// Nothing for the round to make or gather and nothing in the bags to turn in: collectables don't stack and the bags
    /// have no room left for any. The run says so instead of going to the appraiser empty-handed.
    /// </summary>
    private bool NoRoomForScripRound()
        => scripPhase && plans.ScripPools.Count > 0
           && plans.ScripPools.All(p => p.Kinds.All(k => k.Count == 0) && ScripPool.Earned(p, ScripBags) == 0);

    /// <summary>Every target reads none left: says once why the round ends (enough scrips, or the bags full of collectables).</summary>
    private void SayScripRoundEnd()
    {
        if (!scripPhase || scripEndSaid) return;
        scripEndSaid = true;
        var minFree = core.Config.Security.MinFreeSlots;
        foreach (var pool in plans.ScripPools.Where(p => p.Kinds.Any(k => !k.Option.Crafted && k.Count > 0)))
        {
            var state = ScripPool.State(pool, ScripBags, ScripFreeSlots, minFree);
            if (state == ScripRoundState.Covered)
                Add(L($"Enough for this round: about {ScripPool.Earned(pool, ScripBags):N0} {plans.Catalog!.ItemNamePlural(pool.Currency)} in your bags."), false);
            else if (state == ScripRoundState.BagsFull)
            {
                // Short for want of room, not for want of trying: the next round earns the rest (progress, see ScripRoundEnd).
                scripCutShort = true;
                Add(L("The bags are nearly full of collectables; turning these in first."), false);
            }
            // An unreachable kind is the real reason even in a round the bags limited: say so, and don't call it cut short.
            else if (pool.Kinds.Any(k => Gather.Unreachable.Contains(k.Option.ItemId) || Fish.Unreachable.Contains(k.Option.ItemId)))
                Add(L("The rest of the round can't be gathered; turning in what's in the bags."), false);
            else if (ScripPool.EndedForRoom(pool, ScripBags, ScripFreeSlots, minFree))
            {
                scripCutShort = true;
                Add(L("The round gathered what your bags have room for; turning these in first."), false);
            }
        }
    }

    /// <summary>
    /// The gatherer left a timed kind of the round for another kind because the timed node closed: says why, once per
    /// change. Switches between normal-node kinds aren't news.
    /// </summary>
    private void SayScripKindChange()
    {
        if (!scripPhase || worker != Worker.Land || Gather.CurrentItem is var item && (item == 0 || item == scripKindSaid)) return;
        var before = scripKindSaid;
        scripKindSaid = item;
        if (before == 0 || PoolOf(item) is not { } pool || !pool.Has(before)) return;
        // Left because its node closed, not because it is in: it still has work.
        if (!workTargets.Any(t => t.ItemId == before && t.Supply == Supply.GatherTimed && Left(t) > 0)) return;
        if (workTargets.Any(t => t.ItemId == item && t.Supply == Supply.GatherTimed)) return;
        if (LandWait(before, GameState.ScheduleNow) is not { } wait || wait <= TimeSpan.Zero || wait == TimeSpan.MaxValue) return;
        var opens = Core.Logic.Estimating.Estimator.Describe(wait);
        Add(L($"{ItemName(before)}'s node is closed (opens in {opens}); gathering {ItemName(item)} meanwhile."), false);
    }

    /// <summary>
    /// More of each scrip collectable the round's leftover materials make (at most 20): only what the bags gained since the
    /// round's gathering began, never the player's own stock or materials the order counts on.
    /// </summary>
    private List<CraftJob> ExtraCollectables()
    {
        var catalog = plans.Catalog!;
        var jobs = new List<CraftJob>();
        var spareSlots = Stock.FreeSlots() - MinFreeSlots;
        foreach (var task in plans.ScripTasks.Where(t => t.Option.Crafted && t.Count > 0))
        {
            if (catalog.RecipesFor(task.Option.ItemId).FirstOrDefault() is not { } recipe) continue;
            var materialsFor = ScripTask.MaterialsForExtras(recipe.Ingredients.Select(i => (i.ItemId, i.Amount)),
                id => GameState.BagCount(id), id => scripMaterialsAtStart.TryGetValue(id, out var before) ? before : null,
                id => core.Config.Stock.Inventory && Items.IsCrystal(id));
            var more = task.ExtraCrafts(materialsFor, spareSlots);
            if (more == 0) continue;
            jobs.Add(new CraftJob(recipe, more, false, task.Option.HighCollectability * 10));
            spareSlots -= more;
        }
        return jobs;
    }

    /// <summary>A replan can drop a kind already gathered. Offer its surplus once, even during a later errand.</summary>
    private bool TurnInDropped(IReadOnlyList<ScripPool> earning)
    {
        var left = ScripHold.TurnInFirst(earning, plans.ScripPools,
            id => plans.ScripStock.Started(id) ? plans.CollectablesHeld(id).Count : 0, plans.LeftOutOfScrips);
        if (left.Count == 0) return false;
        leftoverTurnIn = true;
        StartTurnIn(left);
        return true;
    }

    /// <summary>Collectables made: take them (those of the scrip round, or <paramref name="items"/>) to an appraiser.</summary>
    /// <param name="why">The log line, when it isn't that the collectables are done.</param>
    private void StartTurnIn(IReadOnlyList<uint>? items = null, string? why = null)
    {
        CancelNodeTrip();
        Gather.Pause();
        Gather.Stop();
        StopFisher();
        Stage = RunStage.TurnIn;
        placeTried = false; // the next round's crafting goes back to a crafting place
        Headline = L("Turning in collectables");
        // A planned turn-in need not spend every held collectable. Keep leftovers for the next order, unless this visit
        // is the dropped-round cleanup (explicit items) or turning in more is still necessary to free bag slots.
        var budget = items == null ? AppraisalBudget.For(plans.ScripPools, Appraiser.ScripBalance, PlanService.ScripCap) : null;
        TurnIn.Begin(items ?? plans.ScripTasks.Select(t => t.Option.ItemId).ToList(),
            budget == null ? null : currency => budget.Covered(currency, Appraiser.ScripBalance(currency),
                turnInFirst && Stock.FreeSlots() <= MinFreeSlots), plans.ScripStock.Snapshot(core.Config.Stock.Inventory));
        if (Phase == RunPhase.Pausing) TurnIn.RequestPause();
        Add(why ?? L("Collectables done; turning them in for scrips."), false);
    }

    private int scripSteps;

    /// <summary>Changes with every collectable of the round, turn-in, purchase and book read: the Logbook gives a batch more time for it.</summary>
    private int ScripSteps => scripSteps * 1000 + plans.ScripTasks.Sum(t => plans.CollectablesHeld(t.Option.ItemId).Count);

    /// <summary>Scrips earned: plan again; earn more if still short (up to three rounds), else on to the order.</summary>
    private void AfterTurnIn()
    {
        var leftover = leftoverTurnIn;
        leftoverTurnIn = false;
        // An item left for a saved copy would be made again each round and left again: the rest of the run leaves it out.
        foreach (var item in TurnIn.KeptForSavedCopy) plans.ScripStock.KeepOut(item);
        var first = turnInFirst;
        turnInFirst = false;
        // The run started full to turn these in: from here on the free-slot rule holds, before anything takes a slot.
        // The scrip cap is the reason whenever it cut the turn-in short, even with none taken.
        var stillFull = first ? FullBags.AfterTurnIn(Stock.FreeSlots(), MinFreeSlots, TurnIn.Capped) : null;
        if (stillFull != null && TurnIn.Capped)
        {
            Stop(stillFull, true, now: true);
            return;
        }
        // Another round would end the same way: say why and stop. Leftovers below the appraiser's minimum just stay.
        if (TurnIn.TurnedIn == 0 && !leftover)
        {
            Stop(TurnIn.Problem ?? L("The appraiser took none of the collectables."), true, now: true);
            return;
        }
        if (stillFull != null)
        {
            Stop(stillFull, true, now: true);
            return;
        }
        scripSteps++;
        if (TurnIn.TurnedIn == 0) Add(L("The appraiser took none of the leftover collectables; going on without them."), false);
        // A dropped-kind visit can leave other kinds from this round waiting for the next stop. The run's own leftovers
        // never become the next round's starting copies; the originals and anything added later stay protected.
        if (!leftover) plans.ScripStock.EndRound(GameState.Collectables);
        scripPhase = false;
        if (!LogMaterialsReady(afterRetainers: false)) return;
        plans.Rebuild();
        ResetForNextPlan();
        var stillShort = plans.ScripTasks.Count > 0;
        var cutShort = scripCutShort;
        scripCutShort = false;
        // Rounds that buy no book in between go nowhere; a batch of books that needs several rounds is fine, and so is
        // one the bags cut short (each such round still earns scrips).
        var (step, rounds) = ScripRoundEnd.After(TurnIn.TurnedIn > 0, leftover, stillShort, scripRounds, stillShort && ScripBuysNow() > 0, cutShort);
        scripRounds = rounds;
        switch (step)
        {
            case ScripRoundStep.StopNoProgress:
                Stop(L("Still short of scrips after three rounds of collectables without buying anything with them; the plan says how many are missing."), true, now: true);
                return;
            case ScripRoundStep.BookStop:
                BeginBookStop();
                return;
            case ScripRoundStep.AnotherRound:
                scripPhase = true;
                if (leftover) LogScripRound("Earning scrips first: ");
                else if (cutShort) Add(L($"Turned in; another round for the rest: {ScripTaskList()}."), false);
                else Add(L("Still short of scrips; another round of collectables."), true);
                break;
            default:
                // A leftover turn-in that brought nothing has said so already; it earned nothing.
                if (TurnIn.TurnedIn > 0) Add(L("Scrips earned; on to the order."), false);
                break;
        }
        StartRetainers();
    }

    /// <summary>The turn-in under way is the one-off one of a dropped round's collectables (see <see cref="ScripRoundEnd"/>).</summary>
    private bool leftoverTurnIn;

    /// <summary>Clears what one plan's stages left behind before the next plan starts.</summary>
    private void ResetForNextPlan()
    {
        extrasCrafted = false;
        scripYieldForRoom = false;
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
            if (Phase == RunPhase.Stopping) { Stop(pendingStop ?? L("Stopped."), pendingStopProblem, now: true); return; }
            if (Phase == RunPhase.Pausing && (Books.IsPaused || Books.Finished)) { PauseErrand(); return; }
            if (Phase != RunPhase.Running || !Books.Finished) return;
            scripSteps++;
            plans.Invalidate();
            ReadBooks();
            return;
        }
        // A pause starts the book afresh afterwards: the time paused doesn't count against its tries.
        if (Phase is RunPhase.Pausing) { Phase = RunPhase.Paused; Headline = L("Paused"); reading.Reset(); return; }
        if (Phase != RunPhase.Running) return;
        if (!toLearn.TryPeek(out var item)) { plans.Invalidate(); StartAfterLearning(); return; }
        var name = plans.Catalog!.ItemName(item);
        Headline = L("Learning");
        Detail = L($"Reading {name}");

        // Reading a book asks nothing (the game only says what was learned): a Yes/No that is up is someone else's and is
        // left alone. The next book waits until the character is free: a use sent during the last one's cast or the lock
        // after it is dropped by the game without a word.
        var read = reading.Tick(item, Learned(item));
        switch (read.Step)
        {
            case BookStep.Learned:
                Add(L($"Learned {name}."), false);
                toLearn.Dequeue();
                plans.Invalidate();
                return;
            case BookStep.Failed:
                Stop(read.ByHand ? L($"Couldn't read {name}: {read.Why}. Use it from your bags yourself, then start again.") : L($"Couldn't read {name}: {read.Why}."), true);
                return;
        }
    }

    /// <summary>Master books by their recipe book flag, folklore tomes by the item's learned state.</summary>
    private bool Learned(uint item)
    {
        var book = plans.Catalog!.MasterBooks.FirstOrDefault(b => b.ItemId == item);
        return book != null ? PlanService.IsBookLearned(book.Id) : ItemUnlocks.IsLearned(item);
    }
}
