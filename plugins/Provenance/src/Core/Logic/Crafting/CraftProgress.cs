using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Crafting;

internal enum CraftStep
{
    Idle, NextRecipe, LeaveStance, SwitchJob, Repair, Materia, Consumables, Solve, OpenRecipe, Ingredients,
    Synthesize, Acting, WaitResult, AfterCraft, Paused, WaitingForReadyRecipe, Finished, Failed
}

/// <summary>The batch can inspect this frame without changing the worker's step, repair or pause request.</summary>
internal readonly record struct CraftBatchStatus(CraftStep Step, bool ResultNeedsReview, bool CloseFailed,
    bool ClosingQueue, DateTime? CloseStarted, bool WaitingForSynthesis)
{
    public string CloseTimeoutMessage => Step switch
    {
        _ when Step == CraftStep.AfterCraft || WaitingForSynthesis
            => L("A synthesis is still open. Finish it before starting again."),
        CraftStep.Repair => L("The repair took too long. Check your gear before resuming."),
        CraftStep.Materia => L("Materia extraction took too long. Check your gear before resuming."),
        CraftStep.LeaveStance => L("Couldn't close the crafting log."),
        _ => L("The game stayed busy while preparing this recipe.")
    };
}

/// <summary>Tracks the crafter's handover across a confirmed result, its archive and the closing notebook.</summary>
internal sealed class CraftProgress
{
    public CraftStep Step { get; private set; }
    public bool Finished => Step is CraftStep.Finished or CraftStep.Failed;
    public bool FinalRepairPending(int done, int? total)
        => !Finished && CraftRepair.Handoff(done, total, PauseRequested) == CraftHandoff.FinishRecipe;
    public CraftStep AfterLeave { get; set; }
    public bool PauseRequested { get; private set; }
    public bool LeaveStanceOnPause { get; private set; }
    public string? Failure { get; private set; }
    public bool ResultNeedsReview { get; private set; }
    public bool LogClosePending { get; private set; }
    private bool ClosingQueue => Step == CraftStep.LeaveStance && AfterLeave == CraftStep.Finished;
    private CraftRepair? repair;
    /// <summary>A close was pending as the worker went to leave stance (the materia check right after the last archive).</summary>
    private bool closeBeforeLeave;
    public CraftRepair Repair => repair ??= new();

    public CraftBatchStatus BatchStatus => new(Step, ResultNeedsReview, Step == CraftStep.Failed && LogClosePending,
        ClosingQueue, CloseStarted, repair?.WaitingForSynthesis == true);

    private DateTime? CloseStarted { get; set; }
    private DateTime? heldSince;
    private TimeSpan held;

    // The production guard skips the crafter's tick while the scene is busy. Keep the time already spent closing.
    public CraftBatchStatus ObserveScene(DateTime now, bool busy)
    {
        if (CloseStarted == null) return BatchStatus;
        if (busy) heldSince ??= now;
        else if (heldSince is { } start)
        {
            held += now - start;
            heldSince = null;
        }
        return BatchStatus;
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

    public void Fail(string message, int done = 0, int? total = null, bool reviewResult = false)
    {
        Failure = message;
        ResultNeedsReview = reviewResult;
        Go(CraftStep.Failed, done, total);
    }

    // Sample the outgoing recipe here. Once the step is Failed, a final repair is no longer pending.
    public void Go(CraftStep next, int done = 0, int? total = null)
    {
        var finalRepairPending = FinalRepairPending(done, total);
        if (next == CraftStep.LeaveStance && Step != CraftStep.LeaveStance) closeBeforeLeave = LogClosePending;
        LogClosePending = (Step, next) switch
        {
            // A timed node can request a yield directly, even halfway through a job change.
            // Only ordinary setup can recover when a synthesis blocked the close before it began.
            (CraftStep.LeaveStance, CraftStep.Failed) => finalRepairPending || ClosingQueue
                || LeaveStanceOnPause || AfterLeave == CraftStep.Materia && closeBeforeLeave
                || repair?.WaitingForSynthesis != true,
            (_, CraftStep.Failed) => finalRepairPending,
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
