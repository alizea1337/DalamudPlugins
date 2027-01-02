using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>One ordinary rod trip. All entries retain their own completion checks.</summary>
internal sealed record RodVisit(LogEntry Lead, RodMatch Match, LogEntry[] Companions)
{
    private const int MaxExtra = 7;

    public static RodOptions? Ordinary(LogOpportunity trip)
        => trip is { OpensAt: null, ClosesAt: null, RetryAt: null, Blocked: null } ? trip.Rod : null;

    // Break ties at the front of the current level group. A fish with a cheaper choice elsewhere
    // may still be caught here, but it cannot send the group on the more expensive trip.
    private static RodVisit? Pick(IReadOnlyList<(LogEntry Entry, double Cost, RodOptions Options)> ranked, int spare,
        Func<LogEntry, LogOpportunity?> open)
    {
        var extra = Math.Min(MaxExtra, spare);
        if (extra <= 0 || ranked.Count < 2) return null;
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
                if (cost == first.Cost && canLead) leads.Add((entry, match));
            }
        }
        // Compare current prices first. Even a full group can lose to a cheaper trip.
        // Count eligible matches before applying the slot limit.
        RodVisit? best = null;
        var bestCost = double.PositiveInfinity;
        foreach (var (lead, match) in leads)
        {
            if (!groups.TryGetValue(match, out var members) || members.Count < 2
                || open(lead) is not { } trip || trip.Rod?.CanLead(match) != true) continue;
            // The first eligible lead quotes this trip. Never book it again through a different member.
            groups.Remove(match);
            if (lead != first.Entry && (trip.TravelCost > first.Cost || trip.TravelCost > open(first.Entry)?.TravelCost)) continue;
            var count = trip.TravelCost == bestCost ? best?.Companions.Length ?? 0 : 0;
            if (trip.TravelCost > bestCost || Math.Min(extra, members.Count - 1) <= count) continue;
            var others = members.Where(e => e.ItemId != lead.ItemId && open(e)?.Rod?.Offers(match) == true)
                .Take(extra).ToArray();
            if (others.Length <= count) continue;
            best = new(lead, match, others);
            bestCost = trip.TravelCost;
        }
        return best;
    }

    public static (RodVisit? Visit, LogOpportunity? Trip) ForGuide(IFishingLogWorker guide,
        IReadOnlyList<(LogEntry Entry, double Cost, RodOptions Options)> ranked, DateTimeOffset now, DateTimeOffset? endsAt)
    {
        var seen = new Dictionary<LogEntry, LogOpportunity?>();
        LogOpportunity? Open(LogEntry entry)
        {
            if (seen.TryGetValue(entry, out var known)) return known;
            if (guide.Recorded(entry) != false) return seen[entry] = null;
            var trip = guide.Inspect(entry, now);
            return seen[entry] = trip.DepartsAt > now || trip.ArrivesAt >= endsAt || Ordinary(trip) == null ? null : trip;
        }
        var visit = Pick(ranked, guide.CompanionSlots, Open);
        return visit == null ? default : (visit, Open(visit.Lead));
    }
}
