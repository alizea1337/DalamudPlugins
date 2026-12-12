using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.SavedPlaces;

internal static class HomeBellChoice
{
    internal static EstateAddress? Closest(IReadOnlyCollection<EstateAddress> known, IEnumerable<(EstateAddress Address, double Seconds)> reachable,
        double localSeconds, double citySeconds)
    {
        EstateAddress? best = null;
        var seconds = Math.Min(localSeconds, citySeconds);
        foreach (var candidate in reachable)
        {
            if (candidate.Seconds >= seconds || !known.Contains(candidate.Address)) continue;
            best = candidate.Address;
            seconds = candidate.Seconds;
        }
        return best;
    }
}

/// <summary>Allow furnishings and event objects to load after arriving, until a bell is found or the wait expires.</summary>
internal sealed class BellArrival
{
    private DateTime until;
    public void Begin(DateTime now) => until = now.AddSeconds(5);
    public void Reset() => until = default;
    public bool Waiting(bool found, DateTime now)
    {
        if (!found && now < until) return true;
        Reset();
        return false;
    }
}
