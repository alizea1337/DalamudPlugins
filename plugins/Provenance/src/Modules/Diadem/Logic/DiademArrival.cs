using System;
using Provenance.Core.Logic.Quests;

namespace Provenance.Modules.Diadem.Logic;

/// <summary>Once the destination appears, stop driving the queue or Leave menu. Wait for its objects and opening scene.</summary>
internal sealed class DiademArrival
{
    public enum Result { Travelling, Settling, Arrived, Changed, TimedOut }
    private readonly QuestAreaSettle area = new();
    private DateTime? seenAt;
    private DateTime last;
    public bool Seen => seenAt.HasValue;

    public Result Observe(DateTime now, DateTime deadline, (uint Territory, uint Load) current, uint destination,
        bool busy, bool boundByDuty)
    {
        if (Seen ? now - seenAt >= DiademSafety.Bound : now >= deadline) return Result.TimedOut;
        // A hosted trip can still see the player while the game clears the territory between frames.
        if (current.Territory == 0)
        {
            area.Ready(current, loading: true, now);
            return Result.Settling;
        }
        if (current.Territory != destination) return Seen ? Result.Changed : Result.Travelling;
        seenAt ??= now;
        // A delegated run may withhold ticks through a scene or a load.
        if (now - last > TimeSpan.FromSeconds(2)) area.Ready(current, loading: true, now);
        last = now;
        var leaving = destination != DiademNodes.CurrentTerritory;
        return area.Ready(current, busy || leaving && boundByDuty, now) ? Result.Arrived : Result.Settling;
    }
}
