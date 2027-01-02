using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>One ordinary rod trip. All entries retain their own completion checks.</summary>
internal sealed record RodVisit(LogEntry Lead, LogOpportunity Trip, RodMatch Match, LogEntry[] Companions)
{
    private const int MaxExtra = 7;

    public static RodOptions? Ordinary(LogOpportunity trip)
        => trip is { OpensAt: null, ClosesAt: null, RetryAt: null, Blocked: null } ? trip.Rod : null;

    // Break ties at the front of the current level group. A fish with a cheaper choice elsewhere
    // may still be caught here, but it cannot send the group on the more expensive trip.
    private static RodVisit? Pick(IReadOnlyList<(LogEntry Entry, double Cost, RodOptions Options)> ranked, int spare,
        Func<LogEntry, LogOpportunity?> open, bool refreshed)
    {
        var extra = Math.Clamp(spare, 0, MaxExtra);
        if (ranked.Count == 0) return null;
        var first = ranked[0];
        var groups = new Dictionary<RodMatch, List<LogEntry>>();
        var leads = new List<(LogEntry Entry, RodMatch Match)>();
        foreach (var (entry, cost, options) in ranked)
        {
            Add(options.Primary, true);
            foreach (var (match, canLead) in options.Alternatives) Add(match, canLead);

            void Add(RodMatch match, bool canLead)
            {
                if (!groups.TryGetValue(match, out var group)) groups[match] = group = [];
                if (group.Any(e => e.ItemId == entry.ItemId)) return;
                group.Add(entry);
                // A regional fare can hide different arrivals. Share the original remote trip only.
                if (cost == first.Cost && canLead && (entry == first.Entry || !first.Options.Remote && !options.Remote))
                    leads.Add((entry, match));
            }
        }
        // Compare current prices first. Even a full group can lose to a cheaper trip.
        // Count eligible matches before applying the slot limit.
        RodVisit? best = null;
        foreach (var (lead, match) in leads)
        {
            if (open(lead) is not { } trip || trip.Rod is not { } options || options.Remote != first.Options.Remote) continue;
            // Only the first eligible lead quotes a group, even if its price has risen.
            List<LogEntry>? members = null;
            if (options.CanLead(match)) groups.Remove(match, out members);
            // A cheaper solo trip still wins when its last companion was just recorded.
            if (best == null || trip.TravelCost < best.Trip.TravelCost)
                best = new(lead, trip, options.Primary, []);
            if (trip.TravelCost > best.Trip.TravelCost || members == null
                || Math.Min(extra, members.Count - 1) <= best.Companions.Length) continue;
            var others = members.Where(e => e.ItemId != lead.ItemId && open(e)?.Rod?.Offers(match) == true)
                .Take(extra).ToArray();
            if (others.Length > best.Companions.Length) best = new(lead, trip, match, others);
        }
        if (first.Options.Remote) return best;
        if (!refreshed)
        {
            if (best == null || best.Trip.TravelCost <= first.Cost) return best;
            // A rise can put a previously dearer spot ahead even if the tied leads did not swap.
            if (best.Lead != first.Entry || ranked.Any(r => open(r.Entry)?.TravelCost < best.Trip.TravelCost))
                return null;
            return best;
        }

        // After one refresh, check every primary trip in this section. Keep a group only
        // while its quote holds and no other available spot is cheaper.
        if (best?.Trip.TravelCost > first.Cost) best = null;
        foreach (var (entry, _, _) in ranked)
            if (open(entry) is { Rod: { Remote: false } rod } trip && (best == null || trip.TravelCost < best.Trip.TravelCost))
                best = new(entry, trip, rod.Primary, []);
        return best;
    }

    public static RodVisit? ForGuide(IFishingLogWorker guide,
        IReadOnlyList<(LogEntry Entry, double Cost, RodOptions Options)> ranked, DateTimeOffset now, DateTimeOffset? endsAt,
        bool refreshed)
    {
        var seen = new Dictionary<LogEntry, LogOpportunity?>();
        LogOpportunity? Open(LogEntry entry)
        {
            if (seen.TryGetValue(entry, out var known)) return known;
            if (guide.Recorded(entry) != false) return seen[entry] = null;
            var trip = guide.Inspect(entry, now);
            return seen[entry] = trip.DepartsAt > now || trip.ArrivesAt >= endsAt || Ordinary(trip) == null ? null : trip;
        }
        return Pick(ranked, guide.CompanionSlots, Open, refreshed);
    }
}
