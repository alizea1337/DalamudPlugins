using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Planning;

namespace Provenance.Core.Game;

/// <summary>Capture travel permissions, destinations and prices on the framework thread.
/// Only the map estimates run in the background.</summary>
internal static class TourPlanner
{
    public static VisitTour Compare(IReadOnlyList<TourStop> stops, uint here, Vector3 start, bool keepPriority = false)
    {
        var unlocked = Teleporter.Unlocked();
        return new VisitTour(stops, here, start, DateTime.UtcNow,
            zone => new TourArrival(Travel.Options(unlocked.Where(d => d.TerritoryId == zone && d.Estate == null
                && zone != Travel.Firmament)), Navigator.TimesIn(zone).TeleportSeconds),
            (stop, from, cancel) => Navigator.TravelTimes(stop.Zone, stop.At, stop.Range, from, Travel.MayFlyIn(stop.Zone), cancel, rules: default),
            keepPriority);
    }
}
