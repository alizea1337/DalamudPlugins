using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Crafting;

internal enum CraftStep
{
    Idle, NextRecipe, LeaveStance, SwitchJob, Repair, Materia, Consumables, Solve, OpenRecipe, Ingredients,
    Synthesize, Acting, WaitResult, AfterCraft, Paused, WaitingForReadyRecipe, Finished, Failed
}

/// <summary>Tracks the crafter's handover across a confirmed result, its archive and the closing notebook.</summary>
internal sealed class CraftProgress
{
    public CraftStep Step { get; private set; }
    public CraftStep AfterLeave { get; set; }
    public bool PauseRequested { get; private set; }
    public bool LeaveStanceOnPause { get; private set; }
    public string? Failure { get; private set; }
    public bool ResultNeedsReview { get; private set; }
    public bool LogClosePending { get; private set; }
    public bool ClosingQueue => Step == CraftStep.LeaveStance && AfterLeave == CraftStep.Finished;
    private CraftRepair? repair;
    public CraftRepair Repair => repair ??= new();

    public string CloseTimeoutMessage => Step switch
    {
        _ when Step == CraftStep.AfterCraft || repair?.WaitingForSynthesis == true
            => L("A synthesis is still open. Finish it before starting again."),
        CraftStep.Repair => L("The repair took too long. Check your gear before resuming."),
        CraftStep.Materia => L("Materia extraction took too long. Check your gear before resuming."),
        _ => L("Couldn't close the crafting log.")
    };

    public DateTime? CloseStarted { get; private set; }
    private DateTime? heldSince;
    private TimeSpan held;

    // The production guard skips the crafter's tick while the scene is busy. Keep the time already spent closing.
    public void ObserveScene(DateTime now, bool busy)
    {
        if (CloseStarted == null) return;
        if (busy) heldSince ??= now;
        else if (heldSince is { } start)
        {
            held += now - start;
            heldSince = null;
        }
    }

    public string? CloseFailure(DateTime now)
    {
        CloseStarted ??= now;
        return now - CloseStarted.Value - held >= TimeSpan.FromSeconds(10) ? L("Couldn't close the crafting log.") : null;
    }

    public void StartRecipe() => LogClosePending = false;

    public void RequestPause(bool stopping, bool finishing)
    {
        PauseRequested = true;
        LeaveStanceOnPause = CraftRepair.KeepHandover(LeaveStanceOnPause, stopping, finishing);
    }

    public void RequestYield()
    {
        PauseRequested = true;
        LeaveStanceOnPause = true;
    }

    public void Resume()
    {
        PauseRequested = false;
        LeaveStanceOnPause = false;
    }

    // Archive before a yield can release this recipe. Resuming must never retry the confirmed result.
    public bool ArchiveAndPauseIfRequested(Action archive, Func<bool> preparePause)
    {
        archive();
        if (!PauseRequested) return false;
        Pause(preparePause());
        return true;
    }

    public void Pause(bool logOpen)
    {
        if (LeaveStanceOnPause && logOpen)
        {
            AfterLeave = CraftStep.Paused;
            Go(CraftStep.LeaveStance);
        }
        else Go(CraftStep.Paused);
    }

    public void Fail(string message, bool finalRepairPending, bool reviewResult = false)
    {
        Failure = message;
        ResultNeedsReview = reviewResult;
        Go(CraftStep.Failed, finalRepairPending);
    }

    // The worker samples the outgoing recipe before changing step or clearing it on failure.
    public void Go(CraftStep next, bool finalRepairPending = false)
    {
        LogClosePending = (Step, next) switch
        {
            (_, CraftStep.Failed) => Step == CraftStep.LeaveStance || finalRepairPending,
            (_, CraftStep.LeaveStance) => true,
            // Skips and a check of the outgoing gear can span several ticks after an archive.
            (CraftStep.NextRecipe, CraftStep.NextRecipe or CraftStep.Materia) => LogClosePending,
            (_, CraftStep.NextRecipe) => finalRepairPending,
            _ => false
        };
        Step = next;
        repair = null;
        CloseStarted = heldSince = null;
        held = default;
    }
}
