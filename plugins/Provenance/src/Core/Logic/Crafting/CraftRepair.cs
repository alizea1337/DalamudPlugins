using System;

namespace Provenance.Core.Logic.Crafting;

internal enum RepairStep { Ready, Repair, NextRecipe, Warn, Fail, Wait, ArchiveAndPause }
internal enum CraftHandoff { Continue, FinishRecipe, Pause }
internal enum CraftLogTransition { Other, Archive, Skip, CheckMateria, LeaveStance, Fail }
internal enum RepairReadiness { Ready, Wait, TimedOut }

internal sealed class CraftRepair
{
    private DateTime giveUpAt;
    private DateTime resumeAt;
    private DateTime startBy;

    // A busy scene or refused action can delay the first input. Repeats can still pause before it.
    public bool Started => startBy != default;

    public RepairReadiness BeforeInput(DateTime now, bool sceneBusy, DateTime deadline)
    {
        if (startBy == default) startBy = now.AddSeconds(15);
        if (now > (deadline == default ? startBy : deadline)) return RepairReadiness.TimedOut;
        return sceneBusy ? RepairReadiness.Wait : RepairReadiness.Ready;
    }

    // Only the first submitted input starts the confirmation window. Retries never extend it.
    public static DateTime OnInput(DateTime now, DateTime deadline) => deadline == default ? now.AddSeconds(15) : deadline;

    // A confirmed last result keeps its job until the optional repair is settled and the job
    // is archived. With no current job (null total), a pending pause can take effect.
    public static CraftHandoff Handoff(int done, int? total, bool pauseRequested)
        => done >= total ? CraftHandoff.FinishRecipe : pauseRequested ? CraftHandoff.Pause : CraftHandoff.Continue;

    // Archiving, skipping unavailable recipes and checking materia may span several frames before the log closes.
    public static bool AwaitingLogClose(CraftLogTransition change, bool pending) => change switch
    {
        CraftLogTransition.Archive or CraftLogTransition.LeaveStance => true,
        CraftLogTransition.Skip or CraftLogTransition.CheckMateria or CraftLogTransition.Fail => pending,
        _ => false
    };

    public static bool KeepHandover(bool requested, bool stopping, bool finishing)
        => requested && !(stopping && finishing);

    private static bool Due(int threshold, float condition) => threshold > 0 && condition < threshold;

    // A paused player may have mounted or changed job. There is no craft left to dismount for or defer.
    public static bool SkipFinal(bool recipeDone, bool sameJob, bool mounted) => recipeDone && (!sameJob || mounted);

    public static RepairStep Next(int threshold, float condition, bool recipeDone)
        => Due(threshold, condition) ? RepairStep.Repair : recipeDone ? RepairStep.NextRecipe : RepairStep.Ready;

    // A plain pause needs no game input. A handover to gathering may have to close the log.
    public static RepairStep AfterCraft(RepairStep next, bool pauseRequested, bool leaveStanceOnPause, Func<bool> waitForSynthesis)
    {
        if (next == RepairStep.NextRecipe && pauseRequested && !leaveStanceOnPause) return RepairStep.ArchiveAndPause;
        return waitForSynthesis() ? RepairStep.Wait : next;
    }

    // Before more pieces, stop on a failed repair. A different recipe checks its own gear after switching jobs.
    public static RepairStep Failure(bool recipeDone) => recipeDone ? RepairStep.Warn : RepairStep.Fail;

    // Crafting stance alone also covers the idle notebook, which can safely close for a repair.
    public RepairReadiness Check(DateTime now, bool pending, bool synthesis, bool quick, bool executing)
    {
        if (pending || synthesis || quick || executing)
        {
            if (giveUpAt == default) giveUpAt = now.AddMinutes(5);
            resumeAt = now.AddSeconds(0.6);
        }
        if (now >= resumeAt) return RepairReadiness.Ready;
        return now < giveUpAt ? RepairReadiness.Wait : RepairReadiness.TimedOut;
    }
}
