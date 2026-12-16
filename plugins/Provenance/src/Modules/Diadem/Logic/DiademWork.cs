using System;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Logic;

public enum DiademGoal { Gather, Shopping, Fortune, Skyward }

internal enum DiademToolBlock { None, GearsetWindow, Occupied, Mounted, Scene }

/// <summary>Retry only while equipping is possible. Wait for the worn tool to confirm success.</summary>
internal sealed class DiademTool(uint item, uint startingJob, uint targetJob)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10), Retry = TimeSpan.FromSeconds(3);
    public uint Item => item;
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    private uint expectedJob = startingJob;
    private bool switchSent;
    private DateTime? last, blockedSince;
    private TimeSpan spent, retryAt;
    private int attempts, unblockedFrames;
    private bool submitted;

    public bool CheckJob(uint currentJob, DateTime now, DateTime? equipBy)
    {
        if (Failure != null) return false;
        // Only our initial gearset request can change the class expected for the rest of the trip.
        if (switchSent && currentJob == targetJob) expectedJob = targetJob;
        if (currentJob != expectedJob)
            Failure = L("You changed class during the Diadem trip. Switch back to the gathering class before continuing.");
        else if (currentJob != targetJob && now >= equipBy)
            Failure = L("Could not change to the gathering job.");
        return Failure == null;
    }

    public void RequestGearset(DiademToolBlock block, Func<uint, int> bestGearset, Func<int, bool> equip)
    {
        if (block != DiademToolBlock.None || switchSent || expectedJob == targetJob || Failure != null) return;
        var set = bestGearset(targetJob);
        if (set < 0)
        {
            Failure = L("Save a gearset for the selected gathering job first.");
            return;
        }
        switchSent = true;
        if (!equip(set)) Failure = L("Could not change to the gathering job.");
    }

    public void Pause(DateTime now)
    {
        CountActiveTime(now);
        blockedSince = null;
        unblockedFrames = 0;
    }

    private void CountActiveTime(DateTime now)
    {
        if (last is not { } start) return;
        // A gap between checks is evidence of at most one second of active time.
        spent += TimeSpan.FromTicks(Math.Clamp((now - start).Ticks, 0, TimeSpan.TicksPerSecond));
        last = null;
    }

    public bool Ready(DateTime now, bool wearing, DiademToolBlock block, Func<uint, bool> equip)
    {
        CountActiveTime(now);
        if (!wearing && block != DiademToolBlock.None)
        {
            blockedSince ??= now;
            unblockedFrames = 0;
            var reason = block switch
            {
                DiademToolBlock.GearsetWindow => L("Check for an open gear or gearset window."),
                DiademToolBlock.Mounted => L("You’re mounted."),
                DiademToolBlock.Scene => L("A scene is in progress."),
                _ => L("You’re busy."),
            };
            Status = L($"{reason} Waiting to equip the previous tool…");
            if (now - blockedSince >= TimeSpan.FromMinutes(2))
                Failure = L($"{reason} Couldn’t equip the previous tool within two minutes.");
            return false;
        }
        if (blockedSince != null && ++unblockedFrames >= 3) blockedSince = null;
        if (wearing)
        {
            spent = retryAt = default;
            attempts = 0;
            submitted = false;
            Failure = null;
            return true;
        }
        last = now;
        Status = L("Equipping the previous tool…");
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
