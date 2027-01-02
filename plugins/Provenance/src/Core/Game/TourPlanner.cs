using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Game;

/// <summary>Capture travel permissions, destinations and prices on the framework thread.
/// Only the map estimates run in the background.</summary>
internal static class TourPlanner
{
    public static VisitTour Compare(IReadOnlyList<TourStop> stops, uint here, Vector3 start, DateTime now, bool keepPriority = false)
    {
        var unlocked = Teleporter.Unlocked();
        var bags = GameState.BagCount(1);
        var spendable = RunGil.Spendable(Travel.GilLeft?.Invoke(), bags);
        TourArrival Entry(uint zone)
        {
            var times = Navigator.TimesIn(zone);
            var crystals = Travel.Options(unlocked.Where(d => d.TerritoryId == zone && d.Estate == null && zone != Travel.Firmament));
            return new(crystals, times.TeleportSeconds, times, Travel.MayFlyIn(zone), Nav.OwnNavigator.MayRideIn(zone), spendable, bags);
        }
        return new VisitTour(stops, here, start, now, Entry,
            (stop, from, cancel) => Navigator.TravelTimes(stop.Zone, stop.At, stop.Range, from, Travel.MayFlyIn(stop.Zone), cancel, rules: default),
            keepPriority);
    }
}
