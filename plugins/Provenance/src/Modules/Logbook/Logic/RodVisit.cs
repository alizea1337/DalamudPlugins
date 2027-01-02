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
    public static RodVisit? Pick(IEnumerable<(LogEntry Entry, double Cost, RodOptions Options)> ranked, double lowest, int spare)
    {
        var extra = Math.Min(MaxExtra, spare);
        if (extra <= 0) return null;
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
                if (cost == lowest && canLead) leads.Add((entry, match));
            }
        }
        if (leads.Count == 0) return null;
        var best = leads.MaxBy(l => Math.Min(extra + 1, groups[l.Match].Count));
        var members = groups[best.Match];
        return members.Count < 2 ? null : new(best.Entry, best.Match,
            members.Where(e => e.ItemId != best.Entry.ItemId).Take(extra).ToArray());
    }

    public LogEntry[] Confirm(IFishingLogWorker guide, LogOpportunity lead, DateTimeOffset now, DateTimeOffset? endsAt)
    {
        if (Ordinary(lead)?.CanLead(Match) != true) return [];
        return Companions.Where(e => guide.Recorded(e) == false && guide.Inspect(e, now) is var trip
            && Ordinary(trip)?.Offers(Match) == true && !(trip.DepartsAt > now || trip.ArrivesAt >= endsAt))
            .Take(guide.CompanionSlots).ToArray();
    }
}
