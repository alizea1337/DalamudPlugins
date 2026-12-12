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
