using System;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Logic;

public enum DiademGoal { Gather, Shopping, Fortune, Skyward }

internal enum DiademToolBlock { None, GearsetWindow, Occupied, Mounted, Scene, ClassChanged }

/// <summary>Retry only while equipping is possible. Wait for the worn tool to confirm success.</summary>
internal sealed class DiademTool(uint item)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10), Retry = TimeSpan.FromSeconds(3);
    public uint Item => item;
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    private DateTime? last, blockedSince;
    private string reason = "";
    private TimeSpan spent, retryAt;
    private int attempts;
    private bool submitted;

    public void Pause(DateTime now)
    {
        // A whole deadline without a sample ending on a blocked frame is not evidence of active time.
        CountActiveTime(now, Limit);
        if (now - blockedSince >= TimeSpan.FromMinutes(2))
            Failure = L($"{reason} Couldn’t equip the previous tool within two minutes.");
    }

    private void CountActiveTime(DateTime now, TimeSpan maxGap)
    {
        if (last is not { } start) return;
        var elapsed = now - start;
        if (elapsed > TimeSpan.Zero && elapsed < maxGap) spent += elapsed;
        last = null;
    }

    public bool Ready(DateTime now, bool wearing, DiademToolBlock block, Func<uint, bool> equip)
    {
        if (block == DiademToolBlock.ClassChanged)
        {
            Failure = L("You changed class during the Diadem trip. Switch back to the gathering class before continuing.");
            return false;
        }
        if (wearing)
        {
            last = blockedSince = null;
            spent = retryAt = default;
            attempts = 0;
            submitted = false;
            Failure = null;
            return true;
        }
        if (block != DiademToolBlock.None)
        {
            blockedSince ??= now;
            reason = block switch
            {
                DiademToolBlock.GearsetWindow => L("Check for an open gear or gearset window."),
                DiademToolBlock.Mounted => L("You’re mounted."),
                DiademToolBlock.Scene => L("A scene is in progress."),
                _ => L("You’re busy."),
            };
            Status = L($"{reason} Waiting to equip the previous tool…");
            Pause(now);
            return false;
        }
        blockedSince = null;
        CountActiveTime(now, DiademOrder.InactivityLimit);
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
