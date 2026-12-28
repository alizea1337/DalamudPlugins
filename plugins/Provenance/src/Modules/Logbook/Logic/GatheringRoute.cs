using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Timing;

namespace Provenance.Modules.Logbook.Logic;

internal readonly record struct GatheringSite(uint BaseId, uint Territory, Vector3 Position, double TravelSeconds, bool Timed, uint Mask, uint JobId = 0);

internal readonly record struct GatheringWindow(GatheringSite Site, DateTimeOffset? OpensAt, DateTimeOffset? ClosesAt = null)
{
    public DateTimeOffset? DepartsAt => OpensAt - TimeSpan.FromSeconds(Site.TravelSeconds);
}

internal static class GatheringRoute
{
    /// <summary>Landing and opening the node: a window with less than this left on arrival is missed.</summary>
    private const double OpeningSeconds = 5;

    /// <summary>
    /// Shortest trip among open nodes, otherwise the first opening and the shortest trip to it. With only timed nodes open,
    /// <see cref="GatheringWindow.ClosesAt"/> says when the last of them closes.
    /// </summary>
    /// <param name="avoid">Node groups that failed for this entry: taken only when there is no other.</param>
    public static GatheringWindow? Pick(IReadOnlyCollection<GatheringSite> sites, DateTimeOffset now, IReadOnlySet<uint>? avoid = null)
    {
        if (avoid is { Count: > 0 } && Pick(sites.Where(s => !avoid.Contains(s.BaseId)).ToList(), now) is { } other) return other;
        GatheringWindow? best = null;
        var earliest = TimeSpan.MaxValue;
        var closes = DateTimeOffset.MinValue;
        foreach (var site in sites)
        {
            if (ReachableWindow(site, now) is not var (wait, until)) continue;
            if (wait == TimeSpan.Zero && until > closes) closes = until;
            if (wait > earliest || (wait == earliest && best is { } b && b.Site.TravelSeconds <= site.TravelSeconds)) continue;
            earliest = wait;
            best = new(site, wait == TimeSpan.Zero ? null : now + wait);
        }
        return earliest == TimeSpan.Zero && closes < DateTimeOffset.MaxValue ? best!.Value with { ClosesAt = closes } : best;
    }

    /// <summary>The wait for the first window that can be reached, and when it closes (<see cref="DateTimeOffset.MaxValue"/> for a node that is always open).</summary>
    private static (TimeSpan Wait, DateTimeOffset Closes)? ReachableWindow(GatheringSite site, DateTimeOffset now)
    {
        var mask = site.Mask & Eorzea.AllHours;
        if (!site.Timed || mask == Eorzea.AllHours) return (TimeSpan.Zero, DateTimeOffset.MaxValue);
        if (mask == 0) return null;
        var arrival = now.AddSeconds(site.TravelSeconds + OpeningSeconds);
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
        var end = hour;
        while (IsOpen(end)) end++;
        var opens = DateTimeOffset.UnixEpoch.AddSeconds(hour * Eorzea.RealSecondsPerHour);
        return (opens > now ? opens - now : TimeSpan.Zero, DateTimeOffset.UnixEpoch.AddSeconds(end * Eorzea.RealSecondsPerHour));
    }
}
