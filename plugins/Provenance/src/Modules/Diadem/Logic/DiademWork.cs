using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Diadem.Logic;

public enum DiademGoal { Gather, Shopping, Fortune, Skyward }

internal static class DiademWork
{
    // Gather and Shopping keep AutoHook paused during travel too.
    public static RunWork Of(DiademGoal goal, bool fishTarget, bool fishingNow, RunWork? ingredient)
        => goal switch
        {
            DiademGoal.Gather or DiademGoal.Shopping when fishTarget => RunWork.Fishing,
            DiademGoal.Skyward => ingredient ?? (fishingNow ? RunWork.Fishing : RunWork.None),
            _ => RunWork.None,
        };
}
