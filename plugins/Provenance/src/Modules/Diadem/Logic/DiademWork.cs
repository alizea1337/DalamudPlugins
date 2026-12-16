using System;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Logic;

public enum DiademGoal { Gather, Shopping, Fortune, Skyward }

/// <summary>One equip attempt per change. Wait for the equipped slot to confirm it before gathering.</summary>
internal sealed class DiademTool(uint item)
{
    public uint Item => item;
    public string? Failure { get; private set; }
    private DateTime? deadline;
    private bool pressed;

    public bool Ready(DateTime now, bool wearing, bool canEquip, Func<uint, bool> equip)
    {
        if (wearing)
        {
            deadline = null;
            pressed = false;
            return true;
        }
        deadline ??= now.AddSeconds(10);
        if (now >= deadline) Failure = L("The previous tool wasn’t equipped in time. Check your gear before continuing.");
        else if (!pressed && canEquip)
        {
            pressed = equip(item);
            if (!pressed) Failure = L("Couldn’t equip the required gathering tool. Check your Armoury Chest and bags.");
        }
        return false;
    }
}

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
