using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Timing;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>Point is zero if this discovery cannot share a node. Site-wide cooldowns use the base ID instead.</summary>
internal readonly record struct DiscoveryStop(uint Point, bool Local, bool SameJob, DateTimeOffset? ScheduledClose = null,
    DateTimeOffset? ScheduledOpen = null)
{
    // Trip estimates, not gil, separate destinations outside the current zone.
    public long Priority => NodeChoice.Score(false, Local ? 0 : 1, null, SameJob);
}

internal readonly record struct GatheringSite(uint BaseId, uint Territory, Vector3 Position, double TravelSeconds, bool Timed, uint Mask,
    uint JobId = 0, uint Point = 0)
{
    public DiscoveryStop Stop(GatheringDiscovery item, uint here, uint currentJob)
        => new(item.Direct ? Point : 0, Territory == here, JobId == currentJob);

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
    // LogSession's limits, retries and departure countdowns all run on the local clock.
    public static LogOpportunity LocalTime(LogOpportunity trip, DateTimeOffset at, DateTimeOffset now)
        => trip with
        {
            OpensAt = ScheduleClock.Translate(trip.OpensAt, at, now),
            DepartsAt = ScheduleClock.Translate(trip.DepartsAt, at, now),
            ArrivesAt = ScheduleClock.Translate(trip.ArrivesAt, at, now),
            ClosesAt = ScheduleClock.Translate(trip.ClosesAt, at, now),
            // Samples from different frames still share the same server opening and closing times.
            Land = trip.Land is { } stop ? stop with { ScheduledClose = trip.ClosesAt, ScheduledOpen = trip.OpensAt } : null,
        };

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
            var window = site.Timed ? NodeWindow.Reachable(site.Mask, now, site.TravelSeconds, deferred)
                : new NodeWindow(TimeSpan.Zero, DateTimeOffset.MaxValue);
            if (window is not var (wait, until)) continue;
            if (wait == TimeSpan.Zero && until > closes) closes = until;
            if (wait > earliest || (wait == earliest && best is { } b && b.Site.TravelSeconds <= site.TravelSeconds)) continue;
            earliest = wait;
            best = new(site, wait == TimeSpan.Zero ? null : now + wait);
        }
        return earliest == TimeSpan.Zero && closes < DateTimeOffset.MaxValue ? best!.Value with { ClosesAt = closes } : best;
    }
}
