using System;
using Provenance.Core.Logic.Quests;

namespace Provenance.Modules.Diadem.Logic;

/// <summary>Once the destination appears, stop driving the queue or Leave menu. Wait for its objects and opening scene.</summary>
internal sealed class DiademArrival
{
    public enum Result { Travelling, Settling, Arrived, Changed, TimedOut }
    public static readonly TimeSpan LoadLimit = TimeSpan.FromMinutes(2);
    private readonly QuestAreaSettle area = new();
    private DateTime? seenAt;
    private DateTime last;
    public bool Seen => seenAt.HasValue;

    public Result Observe(DateTime now, DateTime deadline, (uint Territory, uint Load) current, uint destination,
        bool busy, bool boundByDuty)
    {
        if (!Seen && now >= deadline) return Result.TimedOut;
        if (current.Territory != destination) return Seen ? Result.Changed : Result.Travelling;
        seenAt ??= now;
        if (now - seenAt >= DiademSafety.Bound) return Result.TimedOut;
        // A delegated run may withhold ticks through a scene or a load.
        if (now - last > TimeSpan.FromSeconds(2)) area.Ready(current, loading: true, now);
        last = now;
        var leaving = destination != DiademNodes.CurrentTerritory;
        return area.Ready(current, busy || leaving && boundByDuty, now) ? Result.Arrived : Result.Settling;
    }
}
