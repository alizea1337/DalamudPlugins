using System;

namespace Provenance.Core.Logic.Crafting;

internal enum RepairStep { Ready, Repair, NextRecipe, Warn, Fail }
internal enum RepairReadiness { Ready, Wait, TimedOut }

internal sealed class CraftRepair
{
    private DateTime giveUpAt;
    private DateTime resumeAt;

    public static bool Due(int threshold, float condition) => threshold > 0 && condition < threshold;

    // A paused player may have mounted or changed job. There is no craft left to dismount for or defer.
    public static bool SkipFinal(bool recipeDone, bool sameJob, bool mounted) => recipeDone && (!sameJob || mounted);

    // A final repair can warn, but must never turn a completed order into a failed craft.
    public static RepairStep Next(int threshold, float condition, bool recipeDone, bool queued, bool timedOut)
    {
        if (!Due(threshold, condition)) return recipeDone ? RepairStep.NextRecipe : RepairStep.Ready;
        if (!timedOut) return RepairStep.Repair;
        return recipeDone && !queued ? RepairStep.Warn : RepairStep.Fail;
    }

    // Crafting stance alone also covers the idle notebook, which can safely close for a repair.
    public RepairReadiness Check(DateTime now, bool pending, bool synthesis, bool quick, bool executing)
    {
        if (pending || synthesis || quick || executing)
        {
            if (giveUpAt == default) giveUpAt = now.AddMinutes(5);
            resumeAt = now.AddSeconds(0.6);
        }
        if (now >= resumeAt) return RepairReadiness.Ready;
        return now >= giveUpAt ? RepairReadiness.TimedOut : RepairReadiness.Wait;
    }
}
