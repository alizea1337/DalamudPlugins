using System;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// A ward's furnishings are built from the first complete list on, and count once a list has stood for a moment: the map is then mostly
/// there when the first trip asks. Edits to one arrangement share a refresh.
/// </summary>
internal sealed class YardChanges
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

    public YardSnapshot? Observe(YardSnapshot? sight, TimeSpan now)
    {
        if (sight == null)
        {
            candidate = null;
            interrupted = Pending = true;
            return null;
        }
        Visit = sight.Visit;
        if (!Same(candidate, sight)) { candidate = sight; since = now; }
        var current = Same(Accepted, sight);
        Pending = (!current || interrupted) && now - since < Steady;
        if (Pending)
        {
            if (Accepted != null) return null;
            Accepted = sight;
            return sight;
        }
        interrupted = false;
        if (!Settled && current) lastRefresh = now;
        Settled = true;
        if (current) return null;
        if (lastRefresh is { } last && now - last < RefreshGap) { Pending = true; return null; }
        Accepted = sight;
        lastRefresh = now;
        return sight;
    }

    private static bool Same(YardSnapshot? a, YardSnapshot b) => a?.Visit == b.Visit && a.Hash == b.Hash;
}
