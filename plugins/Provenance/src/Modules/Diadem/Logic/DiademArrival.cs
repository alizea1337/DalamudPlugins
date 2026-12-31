using System;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Diadem.Logic;

/// <summary>Once the destination appears, stop driving the queue or Leave menu. Wait for its objects and opening scene.</summary>
internal sealed class DiademArrival
{
    public enum Result { Travelling, Settling, Arrived, Changed, TimedOut }
    private readonly QuestAreaSettle area = new();
    private DateTime? seenAt, settlingSince;
    private DateTime last;
    public bool Seen => seenAt.HasValue;

    // The owner withholds ticks while bags, job or player data load. A known destination still counts,
    // but no part of an unavailable frame counts towards the two seconds of stable objects.
    public void Pause(DateTime now, DateTime deadline, bool atDestination)
    {
        area.Ready(default, loading: true, now);
        if (atDestination && now < deadline) seenAt ??= now;
    }

    public Result Observe(DateTime now, DateTime deadline, (uint Territory, uint Load) current, uint destination,
        bool busy, bool boundByDuty)
    {
        if (Expired(now, deadline)) return Result.TimedOut;
        // A hosted trip can still see the player while the game clears the territory between frames.
        if (current.Territory == 0)
        {
            Pause(now, deadline, atDestination: false);
            return Result.Settling;
        }
        if (current.Territory != destination) return Seen ? Result.Changed : Result.Travelling;
        seenAt ??= now;
        settlingSince ??= now;
        // A delegated run may withhold ticks through a scene or a load.
        if (now - last > TimeSpan.FromSeconds(2)) area.Ready(current, loading: true, now);
        last = now;
        var leaving = destination != DiademNodes.CurrentTerritory;
        return area.Ready(current, busy || leaving && boundByDuty, now) ? Result.Arrived : Result.Settling;
    }

    // The destination can be published before the loading screen clears. Only the first usable
    // destination frame starts the scene allowance. Neither timer restarts after an interruption.
    private bool Expired(DateTime now, DateTime deadline)
    {
        if (settlingSince is { } ready) return now - ready >= DiademSafety.Bound;
        if (seenAt is { } seen) return now - seen >= DiademOrder.LoadLimit;
        return now >= deadline;
    }
}
