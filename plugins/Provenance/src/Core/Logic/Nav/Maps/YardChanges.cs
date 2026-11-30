using System;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>Wait for a loaded, steady set of ward furnishings before building it. Edits to one arrangement share a refresh.</summary>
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
        if (Pending) return null;
        interrupted = false;
        if (current) return null;
        if (lastRefresh is { } last && now - last < RefreshGap) { Pending = true; return null; }
        Accepted = sight;
        lastRefresh = now;
        return sight;
    }

    private static bool Same(YardSnapshot? a, YardSnapshot b) => a?.Visit == b.Visit && a.Hash == b.Hash;
}
