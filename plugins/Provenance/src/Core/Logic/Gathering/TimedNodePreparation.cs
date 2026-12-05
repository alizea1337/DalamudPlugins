using System;

namespace Provenance.Core.Logic.Gathering;

public enum TimedNodeStep { Ready, Wait, Dismount, Equip, Sneak, TimedOut }

/// <summary>Only release the trip after the server shows the required job and protection.</summary>
public sealed class TimedNodePreparation
{
    private DateTime? started;
    private DateTime nextAttempt;

    public static bool CanSneak(uint nodeTerritory, uint here, int level) => nodeTerritory == here && level >= 8;

    public static bool WithinLead(TimeSpan wait, TimeSpan lead) => wait > TimeSpan.Zero && wait <= lead;

    public static bool ShouldSetOut(TimeSpan wait, TimeSpan lead, bool travelAhead, bool near)
        => travelAhead && !near && WithinLead(wait, lead);

    public void Reset()
    {
        started = null;
        nextAttempt = default;
    }

    public TimedNodeStep Next(DateTime now, uint requiredJob, uint currentJob, bool blocked, bool mounted, bool needsSneak)
    {
        if (!blocked && currentJob == requiredJob && !needsSneak)
        {
            Reset();
            return TimedNodeStep.Ready;
        }
        started ??= now;
        if (now - started.Value >= TimeSpan.FromSeconds(15)) return TimedNodeStep.TimedOut;
        if (blocked || now < nextAttempt) return TimedNodeStep.Wait;
        nextAttempt = now.AddSeconds(1.5);
        if (mounted) return TimedNodeStep.Dismount;
        return currentJob != requiredJob ? TimedNodeStep.Equip : TimedNodeStep.Sneak;
    }
}
