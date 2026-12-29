using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// A ward's furnishings are built from the first complete list on, and count once a list has stood for a moment: the map is then mostly
/// there when the first trip asks. Edits to one arrangement share a refresh.
/// </summary>
/// <param name="last">What stood in each ward when it was last seen, kept over the visits. The same in full is the whole of it: no wait then.</param>
internal sealed class YardChanges(IDictionary<YardVisit, IReadOnlyList<YardRecord>>? last = null)
{
    private static readonly TimeSpan Steady = TimeSpan.FromSeconds(3), RefreshGap = TimeSpan.FromSeconds(5);
    private YardSnapshot? candidate;
    private TimeSpan since;
    private TimeSpan? lastRefresh;
    private bool interrupted = true;

    public YardSnapshot? Accepted { get; private set; }
    public YardVisit? Visit { get; private set; }
    public bool Pending { get; private set; } = true;
    /// <summary>A list has stood long enough since the ward was entered. Until then <see cref="Accepted"/> may still lack objects.</summary>
    public bool Settled { get; private set; }
    /// <summary>The list that settled, or the one looked at until then, is the last visit's in full.</summary>
    public bool AsLastVisit { get; private set; }

    public YardSnapshot? Observe(YardSnapshot? sight, TimeSpan now)
    {
        if (sight == null)
        {
            candidate = null;
            interrupted = Pending = true;
            return null;
        }
        Visit = sight.Visit;
        if (!Same(candidate, sight))
        {
            candidate = sight;
            since = now;
            if (!Settled) AsLastVisit = last != null && last.TryGetValue(sight.Visit, out var stood) && SameInFull(stood, sight.Records);
        }
        var current = Same(Accepted, sight);
        Pending = (!current || interrupted) && now - since < Steady && (Settled || !AsLastVisit);
        if (Pending)
        {
            if (Accepted != null) return null;
            Accepted = sight;
            return sight;
        }
        interrupted = false;
        if (Settled && current) return null;
        if (lastRefresh is { } before && now - before < RefreshGap) { Pending = true; return null; }
        // A list that counts for being the last visit's may still grow: what comes on top is built without the gap between two edits.
        if (Settled || !AsLastVisit) lastRefresh = now;
        Settled = true;
        if (last != null) last[sight.Visit] = sight.Records;
        if (current) return null;
        Accepted = sight;
        return sight;
    }

    /// <summary>Thing by thing, in any order: a wrong yes would let a trip off before the ward has loaded. An empty list says nothing.</summary>
    private static bool SameInFull(IReadOnlyList<YardRecord> stood, IReadOnlyList<YardRecord> now)
        => stood.Count > 0 && stood.Count == now.Count && stood.Select(r => r.Grid).Order().SequenceEqual(now.Select(r => r.Grid).Order());

    private static bool Same(YardSnapshot? a, YardSnapshot b) => a?.Visit == b.Visit && a.Hash == b.Hash;
}
