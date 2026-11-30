using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Timing;

namespace Provenance.Modules.Logbook.Logic;

internal readonly record struct GatheringSite(uint BaseId, uint Territory, Vector3 Position, double TravelSeconds, bool Timed, uint Mask, uint JobId = 0);

internal readonly record struct GatheringWindow(GatheringSite Site, DateTimeOffset? OpensAt)
{
    public DateTimeOffset? DepartsAt => OpensAt - TimeSpan.FromSeconds(Site.TravelSeconds);
}

internal static class GatheringRoute
{
    /// <summary>Shortest trip among open nodes, otherwise the first opening and the shortest trip to it.</summary>
    public static GatheringWindow? Pick(IEnumerable<GatheringSite> sites, DateTimeOffset now)
    {
        GatheringWindow? best = null;
        var earliest = TimeSpan.MaxValue;
        foreach (var site in sites)
        {
            var wait = ReachableWindow(site, now);
            if (wait == null || wait > earliest || (wait == earliest && best is { } b && b.Site.TravelSeconds <= site.TravelSeconds)) continue;
            earliest = wait.Value;
            best = new(site, wait == TimeSpan.Zero ? null : now + wait);
        }
        return best;
    }

    private static TimeSpan? ReachableWindow(GatheringSite site, DateTimeOffset now)
    {
        var mask = site.Mask & Eorzea.AllHours;
        if (!site.Timed || mask == Eorzea.AllHours) return TimeSpan.Zero;
        if (mask == 0) return null;
        var arrival = now.AddSeconds(site.TravelSeconds);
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
        return opens > now ? opens - now : TimeSpan.Zero;
    }
}
