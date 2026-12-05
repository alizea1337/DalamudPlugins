using System;
using System.Linq;
using ECommons;
using Provenance.Core.Workers;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: pausing, resuming, stopping, and how a run ends.
internal sealed partial class RunEngine
{
    // ------------------------------------------------------------------ controls

    private bool LandWorkInProgress => Gather.OpeningNode || Gather.NodeWindowOpen || Gather.UpkeepBusy || UpkeepOpen;

    /// <summary>Soft pause: finishes the node being gathered, the catch under way or the item being crafted, then stops.</summary>
    public void Pause()
    {
        if (Phase != RunPhase.Running) return;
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
        else if (Stage == RunStage.ToPlace) Headline = L($"Pausing at {toPlaceWhat}");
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
        var wasPaused = Phase == RunPhase.Paused;
        Phase = RunPhase.Running;
        if (Stage == RunStage.Vendors) Shopper.Resume();
        else if (Stage == RunStage.Retainers) Retainers.Resume();
        else if (Stage == RunStage.Hunt) Hunt.Resume();
        else if (Stage == RunStage.Craft || craftingBetween) Crafter.Resume();
        else if (Stage == RunStage.Return && wasPaused && !Home.Begin(core.Config.AfterOrder, startedAt) && pendingEnd is { } end)
        {
            pendingEnd = null;
            End(RunPhase.Finished, end.Headline, end.Detail, end.Problem);
            return;
        }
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
            RunStage.Learn => L("Learning"),
            RunStage.Retainers => L("Taking items from retainers"),
            RunStage.Vendors => L("Buying from vendors"),
            RunStage.Hunt => L("Farming monster drops"),
            RunStage.Return => L("Heading back"),
            RunStage.ToPlace => L($"Going to {toPlaceWhat}"),
            RunStage.TurnIn => L("Turning in collectables"),
            RunStage.Gather when worker == Worker.Fish => L("Fishing"),
            _ => L("Gathering"),
        };
        Add(L("Resumed."), false);
    }

    /// <summary>
    /// Ends the run. During a craft it waits for that craft to finish (materials are lost otherwise),
    /// unless <paramref name="now"/> is set because the game or a plugin went away. A rod that is out
    /// is reeled in either way (the fisher keeps its ticks for that after the run).
    /// </summary>
    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        reason ??= L("Stopped.");
        if (!now && Crafting && Crafter.MidCraft)
        {
            pendingStop = reason;
            pendingStopProblem = problem;
            Crafter.RequestPause();
            Phase = RunPhase.Stopping;
            Headline = L("Stopping after this craft");
            Add(L("Stopping once the current craft is finished."), problem);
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
            if (Stage == RunStage.Learn && buyingBooks && Books.NeedsReview) scripReview = Books.Failure;
            if (Stage == RunStage.TurnIn && TurnIn.NeedsReview) scripReview = TurnIn.Failure;
        }
        Hunt.Cancel();
        Home.Cancel();
        pendingEnd = null;
        buyingBooks = false;
        End(RunPhase.Stopped, problem ? L("Stopped") : L("Stopped by you"), reason, problem);
    }

    private void Finish()
    {
        if (!hosted && scripPhase && !extrasCrafted && ExtraCollectables() is { Count: > 0 } extra)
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
        if (skipped.Count == 0 && timedOrderGathering?.Complete() == true)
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
        var headline = skipped.Count > 0 ? L("Order not finished") : L("Order done");
        if (!hosted && Home.Begin(core.Config.AfterOrder, startedAt))
        {
            pendingEnd = (headline, detail, skipped.Count > 0);
            Stage = RunStage.Return;
            Headline = L($"{headline}; heading back");
            Add(detail, skipped.Count > 0);
            return;
        }
        End(RunPhase.Finished, headline, detail, skipped.Count > 0);
    }

    /// <summary>The trip after the order: when it's over (or failed), the run ends with the order's result.</summary>
    private void TickReturn()
    {
        Detail = Home.Status;
        if (!Home.Finished || pendingEnd is not { } end) return;
        if (Home.Failure is { } why) Add(L($"Couldn't get back: {why}"), true);
        pendingEnd = null;
        End(RunPhase.Finished, end.Headline, end.Detail, end.Problem);
    }

    private void End(RunPhase phase, string headline, string detail, bool problem)
    {
        // Raphael's serve process (re-planning while crafting) goes with the run, not a few minutes later.
        Crafter.Release("the run ended");
        Phase = phase;
        EndedAt = DateTime.Now;
        Headline = headline;
        Detail = detail;
        NextWindow = null;
        Add(detail, problem);
        Notify(phase == RunPhase.Finished ? L($"{headline} for {plans.Order.Name}. {detail}") : detail, problem);
    }
}
