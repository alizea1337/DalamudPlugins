using System;
using Provenance.Core.Logic.Timing;

namespace Provenance.Core.Logic.Gathering;

/// <summary>First usable opening including the approach and the time to open the node.
/// Wait measures time until the window opens, not time until arrival. A zero wait is available now.</summary>
internal readonly record struct NodeWindow(TimeSpan Wait, DateTimeOffset Closes)
{
    public static NodeWindow? Reachable(uint mask, DateTimeOffset now, double travelSeconds, DateTimeOffset? deferred = null)
    {
        mask &= Eorzea.AllHours;
        if (mask == Eorzea.AllHours) return new(deferred > now ? deferred.Value - now : TimeSpan.Zero, DateTimeOffset.MaxValue);
        if (mask == 0) return null;
        // Travel can overlap a confirmation wait. Opening the node cannot.
        var arrival = now.AddSeconds(travelSeconds);
        if (deferred > arrival) arrival = deferred.Value;
        arrival = arrival.AddSeconds(NodeChoice.OpeningSeconds);
        var hour = (long)Math.Floor(arrival.ToUnixTimeSeconds() / Eorzea.RealSecondsPerHour);
        bool IsOpen(long etHour) => (mask & (1u << (int)((etHour % 24 + 24) % 24))) != 0;
        // Find the opening of the interval containing arrival, or the next opening if arrival is during a gap.
        if (IsOpen(hour))
        {
            while (IsOpen(hour - 1)) hour--;
        }
        else
        {
            while (!IsOpen(hour)) hour++;
        }
        var opens = DateTimeOffset.UnixEpoch.AddSeconds(hour * Eorzea.RealSecondsPerHour);
        var ready = deferred > opens ? deferred.Value : opens;
        return new(ready > now ? ready - now : TimeSpan.Zero, opens + Eorzea.UpFor(mask, opens));
    }
}
