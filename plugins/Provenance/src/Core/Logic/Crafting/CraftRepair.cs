using System;

namespace Provenance.Core.Logic.Crafting;

internal enum RepairReadiness { Ready, Wait, TimedOut }

internal sealed class CraftRepair
{
    private DateTime giveUpAt;
    private DateTime resumeAt;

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
