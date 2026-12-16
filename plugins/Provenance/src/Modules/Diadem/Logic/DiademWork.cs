using System;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Logic;

public enum DiademGoal { Gather, Shopping, Fortune, Skyward }

/// <summary>Retry only while equipping is possible. Wait for the worn tool to confirm success.</summary>
internal sealed class DiademTool(uint item)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10), Retry = TimeSpan.FromSeconds(3);
    public uint Item => item;
    public string? Failure { get; private set; }
    private DateTime? last;
    private TimeSpan spent, waitingForJob, retryAt, switchAt;
    private int attempts;
    private bool submitted, onJob;

    public void Pause(DateTime now)
    {
        if (last is not { } start) return;
        if (onJob) spent += now - start;
        else waitingForJob += now - start;
        last = null;
    }

    public bool Ready(DateTime now, bool wearing, bool canEquip, Func<uint, bool> equip, Action? restoreJob = null)
    {
        if (restoreJob == null && wearing)
        {
            last = null;
            spent = waitingForJob = retryAt = switchAt = default;
            attempts = 0;
            submitted = false;
            Failure = null;
            return true;
        }
        // Charge the interval since the last frame to the wait that was active then.
        Pause(now);
        if (!canEquip) return false;
        last = now;
        onJob = restoreJob == null;
        if (restoreJob != null)
        {
            if (waitingForJob >= Limit) Failure = L("Could not change to the gathering job.");
            else if (waitingForJob >= switchAt)
            {
                switchAt = waitingForJob + Retry;
                restoreJob();
            }
            return false;
        }
        if (spent >= Limit)
            Failure = submitted ? L("The previous tool wasn’t equipped in time. Check your gear before continuing.")
                : L("Couldn’t equip the required gathering tool. Check your Armoury Chest and bags.");
        else if (attempts < 3 && spent >= retryAt)
        {
            ++attempts;
            retryAt = spent + Retry;
            if (equip(item)) submitted = true;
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
