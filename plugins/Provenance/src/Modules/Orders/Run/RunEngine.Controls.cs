using System;
using System.Collections.Generic;
using System.Linq;
using ECommons;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Data;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Scrips;
using Provenance.Core.Game;
using Provenance.Core.Workers;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: pausing, resuming, stopping, and how a run ends.
internal sealed partial class RunEngine
{
    // ------------------------------------------------------------------ controls

    private bool LandWorkInProgress => Gather.NodeUnderWay || Gather.NodeWindowOpen || Gather.UpkeepBusy || UpkeepOpen;

    /// <summary>Soft pause: finishes the node being gathered, the catch under way or the item being crafted, then stops.</summary>
    public void Pause()
    {
        if (Phase != RunPhase.Running) return;
        logCraftPlace?.Reset();
        Phase = RunPhase.Pausing;
        if (placeBetween) CancelNodeTrip();
        if (Crafting)
        {
            Crafter.RequestPause();
            Headline = L("Pausing after this craft");
        }
        else if (Stage == RunStage.Vendors) { Shopper.RequestPause(); Headline = L("Pausing after this vendor"); }
        else if (Stage == RunStage.Retainers) { Retainers.RequestPause(); Headline = L("Pausing after this retainer"); }
        else if (Stage == RunStage.Hunt) { Hunt.RequestPause(); Headline = L("Pausing after this fight"); }
        else if (Stage == RunStage.Learn && buyingBooks) { Books.RequestPause(); Headline = L("Pausing after these purchases"); }
        else if (Stage == RunStage.Learn) Headline = L("Pausing");
        else if (Stage == RunStage.TurnIn) { TurnIn.RequestPause(); Headline = L("Pausing after this turn-in"); }
        else if (Stage == RunStage.ToPlace) Headline = L($"Pausing at {toPlaceWhat}");
        else if (Stage is RunStage.CheckPlace or RunStage.CheckBags or RunStage.CheckRecipes) Headline = L("Pausing");
        else if (Stage == RunStage.Return)
        {
            // The trip after the order stops where it is; Resume sets off again.
            Home.Cancel();
            Phase = RunPhase.Paused;
            Headline = L("Paused on the way back");
            Add(L("Paused on the way back."), false);
            return;
        }
        else if (FishingNow)
        {
            // The rod stays out between casts: the fisher lands the catch under way, then reels in.
            Fish.RequestPause();
            Headline = Fish.View is { Spear: true } ? L("Pausing after this node") : L("Pausing after this catch");
        }
        else if (Stage == RunStage.Gather && !placeBetween && !LandWorkInProgress)
        {
            CancelNodeTrip();
            Gather.Pause();
            Headline = L("Pausing");
        }
        else Headline = L("Pausing after this node");
        Add(L("Pause asked for; finishing what's under way first."), false);
    }

    public void Resume()
    {
        if (Phase is not (RunPhase.Paused or RunPhase.Pausing)) return;
        logCraftPlace?.Reset();
        var wasPaused = Phase == RunPhase.Paused;
        if (wasPaused && (SettingsChangedSincePlanned || ScripFishingDisabled) && Stage is not (RunStage.Return or RunStage.TurnIn))
        {
            // Stages start from the crafting log's stance badly (retainers, vendors, travel): the player leaves it first.
            if (GameState.InCraftingStance)
            {
                Detail = L("Close the crafting log, then resume to plan again with the new settings.");
                Add(Detail, false);
                return;
            }
            if ((scripPhase || ScripShopping) && !Core.Data.Stock.BagsReady(verifyCollectables: true))
            {
                Detail = L("Wait for your bags to finish loading.");
                return;
            }
            Phase = RunPhase.Running;
            PlanAgainForNewSettings();
            return;
        }
        // Bags still loading read as empty: what the player bought there during the pause would be bought a second time.
        if (Stage == RunStage.Learn && buyingBooks && Books.IsPaused && !Core.Data.Stock.BagsReady())
        {
            Detail = L("Wait for your bags to finish loading.");
            Add(Detail, false);
            return;
        }
        Phase = RunPhase.Running;
        if (Stage == RunStage.Vendors) Shopper.Resume();
        else if (Stage == RunStage.Retainers) Retainers.Resume();
        else if (Stage == RunStage.Hunt) Hunt.Resume();
        else if (Stage == RunStage.TurnIn) TurnIn.Resume();
        else if (Stage == RunStage.Learn && buyingBooks) Books.Resume();
        else if (Stage == RunStage.Craft || craftingBetween)
        {
            if (scripYieldForRoom || yielding && orderSpace.Active) Crafter.RequestYield();
            else Crafter.Resume();
        }
        else if (Stage == RunStage.Return && wasPaused && !Home.Begin(core.Config.AfterOrder, startedAt) && pendingEnd is { } end)
        {
            pendingEnd = null;
            End(end.Phase, end.Headline, end.Detail, end.Problem);
            return;
        }
        else if (Stage == RunStage.ToPlace && wasPaused && Home.SteeredAway) ResumeTripToPlace();
        else if (Stage == RunStage.Gather && wasPaused) HandBackToGathering(log: false);
        else if (Stage == RunStage.Gather && worker == Worker.Fish)
        {
            // "Keep going" before the catch was in: the fisher carries on fishing.
            Fish.Resume();
            reelInSince = null;
            reelInHard = false;
        }
        Headline = Crafting ? L("Crafting") : Stage switch
        {
            RunStage.Learn => buyingBooks && !Books.Finished ? L("Buying at the scrip exchange") : L("Learning"),
            RunStage.Retainers => L("Taking items from retainers"),
            RunStage.Vendors => L("Buying from vendors"),
            RunStage.Hunt => L("Farming monster drops"),
            RunStage.Return => L("Heading back"),
            RunStage.ToPlace => L($"Going to {toPlaceWhat}"),
            RunStage.CheckPlace => L("Checking the ground around the saved spot"),
            RunStage.TurnIn => L("Turning in collectables"),
            RunStage.CheckBags => L("Waiting for your bags to load"),
            RunStage.CheckRecipes => L("Checking required quality…"),
            RunStage.Gather when worker == Worker.Fish => L("Fishing"),
            _ => L("Gathering"),
        };
        Add(L("Resumed."), false);
    }

    /// <summary>The run's current stage took its amounts from the plan as it is now.</summary>
    private void TakeAmounts()
    {
        moreSaddlebagStock = false;
        plannedWith.Take(plans.PlannedSettings);
    }

    /// <summary>The planning settings differ from those the run's current amounts were taken with (the order's own runs only).</summary>
    private bool SettingsChangedSincePlanned => !hosted && plannedWith.OutOfDate(plans.CurrentSettings);

    // A routine rebuild can record the new settings while a held round still asks for fish.
    private bool ScripFishingDisabled => scripPhase && ScripHold.FishingDisabled(plans.ScripTasks, plans.CurrentSettings);

    /// <summary>
    /// A running run keeps the amounts of what it's doing now: changing them under a node, a catch or a craft could throw
    /// away or repeat work. Its next stops take theirs from the rebuilt plan. It says so once while it's out of date.
    /// </summary>
    private void NoteSettingsChange()
    {
        if (hosted || Phase != RunPhase.Running || !plannedWith.NoteDue(plans.CurrentSettings)) return;
        Add(L("Settings changed. What the run is doing now keeps its amounts and its next stops use the new settings; pause and resume to plan everything again with them."), false);
    }

    /// <summary>
    /// Resumed after a planning setting changed: everything still to do is worked out again from what's owned now, under
    /// the new settings, and the run goes through its stops again (retainers, books, vendors, drops, gathering,
    /// crafting), as after a round of scrips. What it already got stays counted: owned items by the plan, ordered
    /// items with "Count ordered items I already have" off by what was gained since the run began, timed nodes by the
    /// progress saved on the order, and scrip collectables by keeping the same collectable, counted again.
    /// </summary>
    private void PlanAgainForNewSettings()
    {
        int? before = bookStop ? booksBeforeStop : null;
        var earning = previousPools ?? (scripPhase ? plans.ScripPools : Array.Empty<ScripPool>());
        CancelNodeTrip();
        Gather.Pause();
        Gather.Stop();
        StopFisher();
        Shopper.Cancel();
        Retainers.Cancel();
        Books.Cancel();
        Hunt.Cancel();
        if (placeBetween || Stage == RunStage.ToPlace) Home.Cancel();
        placeBetween = false;
        placeTried = false;
        buyingBooks = false;
        bookStop = false;
        gatheringTally?.ForgetSlot();
        gatheringTally = null;
        Gather.ObserveGatheringSlot = null;
        scripCutShort = false;
        // Rebuilt while still in the scrip phase, so a round under way keeps its collectable, counted again.
        RecountScrips(before);
        ResetForNextPlan();
        TakeAmounts();
        scripPhase = plans.ScripTasks.Count > 0;
        turnInFirst = turnInFirst && Stage == RunStage.CheckRecipes && scripPhase;
        Add(L("Planning again with the new settings, from what you have now."), false);
        CheckBeforeSourcing(earning);
    }

    /// <summary>
    /// Ends the run. During a craft it waits for that craft to finish (materials are lost otherwise),
    /// unless <paramref name="now"/> is set because the game or a plugin went away. A rod that is out
    /// is reeled in either way (the fisher keeps its ticks for that after the run).
    /// </summary>
    public void Stop(string? reason = null, bool problem = false, bool now = false) => StopRun(reason, problem, now, handBack: false);

    /// <param name="handBack">The run ends to hand the character back to its expedition (see <see cref="HostedWait"/>):
    /// a neutral headline and no line of its own (the expedition says why).</param>
    private void StopRun(string? reason, bool problem, bool now, bool handBack)
    {
        continueQueueFor = null;
        if (!Active) return;
        reason ??= L("Stopped.");
        // Allow a craft, its final repair or materia extraction to finish before a normal stop.
        if (!now && Crafting && (Crafter.FinishingCraft || Crafter.ExtractingMateria))
        {
            pendingStop = reason;
            pendingStopProblem = problem;
            Crafter.RequestPause(stopping: !handBack);
            Phase = RunPhase.Stopping;
            if (Crafter.FinishingCraft)
            {
                Headline = L("Stopping after this craft");
                Add(L("Stopping once the current craft is finished."), problem);
            }
            else
            {
                Headline = L("Stopping after the materia extraction");
                Add(L("Stopping once the materia extraction is finished."), problem);
            }
            return;
        }
        Gather.Pause();
        Gather.Stop();
        StopFisher(now: hosted && now);
        CancelNodeTrip();
        cleanup.Cancel();
        cleaning = false;
        Shopper.Cancel();
        Retainers.Cancel();
        Books.Cancel();
        TurnIn.Cancel();
        if (hosted)
        {
            if (Stage == RunStage.Vendors && Shopper.NeedsReview) errandReview = Shopper.Failure;
            if (Stage == RunStage.Gather && Fish.NeedsReview) errandReview = Fish.Failure;
            if (Stage == RunStage.Learn && buyingBooks && (Books.NeedsReview || Books.Unsettled)) errandReview = Books.Failure;
            if (Stage == RunStage.TurnIn && (TurnIn.NeedsReview || TurnIn.Unsettled)) errandReview = TurnIn.Failure;
            if (Stage == RunStage.Retainers && plans.LogStock != null && Retainers.NeedsReview)
                errandReview = Retainers.Failure ?? L("Check the retainer window and your bags before resuming.");
        }
        Hunt.Cancel();
        Home.Cancel();
        pendingEnd = null;
        buyingBooks = false;
        if (handBack) End(RunPhase.Stopped, L("Handed back to the expedition"), reason, problem, log: false);
        else End(RunPhase.Stopped, problem ? L("Stopped") : L("Stopped by you"), reason, problem);
    }

    private void Finish()
    {
        if (!hosted && scripPhase && !scripCutShort && !extrasCrafted && ExtraCollectables() is { Count: > 0 } extra)
        {
            // Leftover materials make more collectables: craft them before going to the appraiser.
            extrasCrafted = true;
            Crafter.Begin(extra);
            Crafter.FinalPass();
            Stage = RunStage.Craft;
            Headline = L("Crafting more collectables");
            Add(L($"Materials left for {extra.Sum(j => j.Crafts)} more {core.Plans.Catalog!.ItemName(extra[0].Recipe.ItemId)}; crafting them too."), false);
            return;
        }
        if (scripPhase) { StartTurnIn(); return; }
        CancelNodeTrip();
        Gather.Pause();
        Gather.Stop();
        StopFisher();
        var skipped = Crafter.History.Where(h => h.Skipped != null).ToList();
        if (skipped.Count == 0 && gatheringTally?.Complete() == true)
        {
            core.Config.Save();
            plans.Invalidate();
        }
        var skippedList = string.Join("; ", skipped.Select(h => $"{core.Plans.Catalog!.ItemName(h.Job.Recipe.ItemId)} ({h.Skipped})"));
        var detail = skipped.Count == 0
            ? L("Everything for this order is gathered and crafted.")
            : skipped.Count == 1
                ? L($"Done, but {skipped.Count} recipe was skipped: {skippedList}.")
                : L($"Done, but {skipped.Count} recipes were skipped: {skippedList}.");
        var missed = NotGotNames();
        if (missed.Length > 0)
            detail = skipped.Count == 0 ? L($"Done, except for what couldn't be got: {missed}.") : detail + " " + L($"Couldn't be got: {missed}.");
        var unfinished = skipped.Count > 0 || missed.Length > 0;
        var headline = unfinished ? L("Order not finished") : L("Order done");
        var running = Phase == RunPhase.Running;
        // A crash on the optional journey home must not revive a completed order.
        // What couldn't be got stays open (MarkDone): the lines that were made are done all the same.
        if (!hosted) MarkDone(complete: skipped.Count == 0);
        if (!hosted && !unfinished) EndCheckpoint(false);
        var advance = !recovered && core.Config.OrderQueue.ShouldContinue(running, hosted, unfinished);
        if (!advance && running && !hosted && ReturnAfterOrder(RunPhase.Finished, headline, detail, unfinished)) return;
        End(RunPhase.Finished, headline, detail, unfinished);
        if (advance) continueQueueFor = Services.PlayerState.ContentId;
    }

    private bool ReturnAfterOrder(RunPhase endPhase, string headline, string detail, bool problem)
    {
        if (!Home.Begin(core.Config.AfterOrder, startedAt)) return false;
        pendingEnd = (endPhase, headline, detail, problem);
        Stage = RunStage.Return;
        Phase = RunPhase.Running;
        Headline = L($"{headline}; heading back");
        Detail = detail;
        Add(detail, problem);
        return true;
    }

    private void AdvanceQueue(ulong character)
    {
        var queue = core.Config.OrderQueue;
        var interruption = QueueInterruption(character);
        var emptied = queue.Pending.Count == 0;
        var reason = queue.Advance(interruption, next =>
        {
            core.Config.Order = next;
            core.Changed();
            plans.RebuildCountingScripsAgain();
            startChecks.Invalidate();
        }, () => TryStart(queued: true) is { } why ? L($"Couldn't start {plans.Order.Name}: {why}") : null);
        if (reason == null)
        {
            // The player may have removed the last entry after the preceding order finished.
            if (emptied && CanReturnFromQueue())
                ReturnAfterOrder(RunPhase.Finished, Headline, Detail, false);
            return;
        }
        var headline = L("Order queue stopped");
        // Ownership and security checks take precedence over a return trip. A recipe that
        // cannot start still honours the configured destination when travel is safe.
        if (interruption == null && CanReturnFromQueue() && ReturnAfterOrder(RunPhase.Stopped, headline, reason, true)) return;
        End(RunPhase.Stopped, headline, reason, true);
    }

    private bool CanReturnFromQueue() =>
        !GameState.AreaLoads.Loading && Services.Objects.LocalPlayer is { IsDead: false } && !InDuty && !Scene.Busy
        && !Services.Condition[ConditionFlag.InCombat] && !Services.Condition[ConditionFlag.Fishing]
        && Navigator.CantMove == null && OtherPlugins.StartBlocker(RunWork.None) == null
        && !FullBags.SlotStop(Stock.FreeSlots(), MinFreeSlots, false) && GilLeft is not <= 0;

    private string? QueueInterruption(ulong character)
    {
        if (!Services.ClientState.IsLoggedIn) return L("You logged out.");
        if (!Services.PlayerState.IsLoaded || character == 0 || Services.PlayerState.ContentId != character)
            return L("The character who started this order is no longer available.");
        if (core.Activities.Blocker(this, usesJournal: true) is { } busy) return busy;
        var max = core.Config.Security.MaxRunMinutes;
        return limits.Expired(max, DateTime.Now)
            ? L($"The run reached its time limit of {max} minutes (Security tab).") : null;
    }

    /// <summary>The trip after the order: when it's over (or failed), the run ends with the order's result.</summary>
    private void TickReturn()
    {
        Detail = Home.Status;
        if (!Home.Finished || pendingEnd is not { } end) return;
        if (Home.Failure is { } why) Add(L($"Couldn't get back: {why}"), true);
        pendingEnd = null;
        End(end.Phase, end.Headline, end.Detail, end.Problem);
    }

    /// <summary>What this run made stays on the order as done, so the next start doesn't make it again.</summary>
    private void MarkDone(bool complete)
    {
        if (doneMarked) return;
        doneMarked = true;
        // With finished items counted, what is held keeps them from being made twice, and used-up ones are to be made again.
        if (plans.CountFinishedTargets) return;
        // After a change of character or a logout the bags are no longer the run's, but its last look at them is.
        var gains = lastGains.AtEnd(GainsNow());
        var open = plans.Order.OpenAmounts();
        if (!plans.Order.MarkDone(complete, gains == null ? null : item => gains.Of(item, plans.Plan[item]?.HqTarget > 0),
                item => plans.Plan[item]?.Needed ?? 0, openAtRunStart, plans.Rebuild, id => notGot.Contains(id) && StillShort(id))) return;
        if (core.Config.InterruptedOrders.GetValueOrDefault(checkpointOwner) is { } saved) saved.NoteFinished(open.Keys, plans.Order);
        core.Config.Save();
        plans.Invalidate();
    }

    private void End(RunPhase phase, string headline, string detail, bool problem, bool log = true)
    {
        if (!hosted) MarkDone(complete: false);
        // Raphael's serve process (re-planning while crafting) goes with the run, not a few minutes later.
        Crafter.Release("the run ended");
        // The next run plans the order from scratch again.
        qualityChecks = null;
        qualityPlan = null;
        previousPools = null;
        plans.ScripStock.Clear();
        if (!hosted) plans.TrackSaddlebag(null);
        if (!hosted && plans.StockAtRunStart != null)
        {
            plans.StockAtRunStart = null;
            plans.Invalidate();
        }
        Phase = phase;
        if (!hosted) EndCheckpoint(problem && !plans.Order.AllDone);
        continueQueueFor = null;
        EndedAt = DateTime.Now;
        Headline = headline;
        Detail = detail;
        NextWindow = null;
        if (!log) return;
        if (Stage != RunStage.TurnIn || !TurnIn.Reported(detail)) Add(detail, problem);
        Notify(phase == RunPhase.Finished ? L($"{headline} for {plans.Order.Name}. {detail}") : detail, problem);
    }
}
