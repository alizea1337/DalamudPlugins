using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Timing;

namespace Provenance.Modules.Logbook.Logic;

internal readonly record struct GatheringSite(uint BaseId, uint Territory, Vector3 Position, double TravelSeconds, bool Timed, uint Mask, uint JobId = 0)
{
    // Break close calls in favour of a discovery with only one source, then the job already equipped.
    // These are ranking weights. Window, departure and run-limit checks use the actual trip estimate.
    public double RankCost(uint currentJob, bool otherSites)
        => TravelSeconds + (otherSites ? 10 : 0) + (JobId == currentJob ? 0 : 5);

    // A slot that hadn't loaded deserves a second look soon. Everything else, and any further failure in the same opening, takes the
    // usual rest (no delay given here) and a long opening's whole remainder, so that the three tries reach later openings.
    // A site-wide rest already keeps everyone away from the group: it isn't held against this entry as well.
    public (TimeSpan? Delay, bool AvoidGroup) AfterFailure(bool retryable, bool missingSlot, DateTimeOffset? lastFailed, TimedNodeWindows windows, DateTimeOffset now)
    {
        if (!Timed || !retryable) return (null, true);
        var avoid = !(windows.DeferredUntil(Territory, BaseId, Mask) > now);
        var open = AirCheck.WindowAge(Mask, now); // null without a window: the whole run is one opening
        var again = lastFailed is { } last && !(last < now - open);
        if (!again) return (missingSlot ? TimedNodeWindows.RecheckAfter : null, avoid);
        TimeSpan? left = open == null ? null : TimedNodeWindows.Closes(Mask, now) - now;
        return (left > LogSession.TryLaterAfter ? left : null, avoid);
    }

    // Using the node up without the entry counts as a try, or an unlucky entry would come round at every opening for ever.
    // A window that closed first costs nothing. The last swing can outlast the window.
    public (bool Over, bool Tried) AfterVisit(bool usedUp, TimedNodeWindows windows, DateTimeOffset now)
        => (usedUp || windows.Wait(Territory, BaseId, Mask, now) != TimeSpan.Zero, usedUp);
}

internal readonly record struct GatheringWindow(GatheringSite Site, DateTimeOffset? OpensAt, DateTimeOffset? ClosesAt = null)
{
    public DateTimeOffset? DepartsAt => OpensAt - TimeSpan.FromSeconds(Site.TravelSeconds);
}

internal static class GatheringRoute
{
    /// <summary>
    /// Shortest trip among open nodes, otherwise the first opening and the shortest trip to it. With only timed nodes open,
    /// <see cref="GatheringWindow.ClosesAt"/> says when the last of them closes.
    /// </summary>
    /// <param name="avoid">Node groups that failed for this entry: taken only when there is no other.</param>
    public static GatheringWindow? Pick(IReadOnlyCollection<GatheringSite> sites, DateTimeOffset now, IReadOnlySet<uint>? avoid = null,
        TimedNodeWindows? windows = null)
    {
        if (avoid is { Count: > 0 } && Pick(sites.Where(s => !avoid.Contains(s.BaseId)).ToList(), now, windows: windows) is { } other) return other;
        GatheringWindow? best = null;
        var earliest = TimeSpan.MaxValue;
        var closes = DateTimeOffset.MinValue;
        foreach (var site in sites)
        {
            var deferred = windows?.DeferredUntil(site.Territory, site.BaseId, site.Mask);
            if (ReachableWindow(site, now, deferred) is not var (wait, until)) continue;
            if (wait == TimeSpan.Zero && until > closes) closes = until;
            if (wait > earliest || (wait == earliest && best is { } b && b.Site.TravelSeconds <= site.TravelSeconds)) continue;
            earliest = wait;
            best = new(site, wait == TimeSpan.Zero ? null : now + wait);
        }
        return earliest == TimeSpan.Zero && closes < DateTimeOffset.MaxValue ? best!.Value with { ClosesAt = closes } : best;
    }

    /// <summary>The wait for the first window that can be reached, and when it closes (<see cref="DateTimeOffset.MaxValue"/> for a node that is always open).</summary>
    private static (TimeSpan Wait, DateTimeOffset Closes)? ReachableWindow(GatheringSite site, DateTimeOffset now, DateTimeOffset? deferred)
    {
        var mask = site.Mask & Eorzea.AllHours;
        if (!site.Timed) return (TimeSpan.Zero, DateTimeOffset.MaxValue);
        if (mask == Eorzea.AllHours) return (deferred > now ? deferred.Value - now : TimeSpan.Zero, DateTimeOffset.MaxValue);
        if (mask == 0) return null;
        // Travel can overlap a confirmation wait. Opening the node cannot.
        var arrival = now.AddSeconds(site.TravelSeconds);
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
        return (ready > now ? ready - now : TimeSpan.Zero, opens + Eorzea.UpFor(mask, opens));
    }
}
