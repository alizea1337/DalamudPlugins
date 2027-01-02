using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Timing;

namespace Provenance.Core.Logic.Gathering;

/// <summary>One eligible timed site including all of its sibling spawns and unlocked landing points.</summary>
internal sealed class TimedNodeSite
{
    public uint TerritoryId { get; }
    public uint BaseId { get; }
    public uint Mask { get; }
    private readonly Vector3[] spawns;
    private readonly double? viaCrystal;

    public TimedNodeSite(uint territoryId, uint baseId, uint mask, Vector3[] spawns, IEnumerable<Vector3?> landings)
    {
        (TerritoryId, BaseId, Mask) = (territoryId, baseId, mask);
        this.spawns = spawns;
        viaCrystal = landings.Select(p => (double?)NodeChoice.FastestTrip(true, Nearest(p))).Min();
    }

    // Unknown distances must not exclude an opening. A shortcut is only an optimistic bound,
    // never an instruction to spend gil. Recalculate the local distance as the character moves.
    public double FastestTrip(uint here, Vector3? position)
    {
        if (TerritoryId != here) return viaCrystal ?? NodeChoice.FastestTrip(true, 0);
        return Math.Min(NodeChoice.FastestTrip(false, Nearest(position)), viaCrystal ?? double.PositiveInfinity);
    }

    private float Nearest(Vector3? from)
    {
        if (from is not { } origin) return 0;
        var shortest = float.PositiveInfinity;
        foreach (var at in spawns) shortest = Math.Min(shortest, TravelTimes.Across(origin, at));
        return float.IsFinite(shortest) ? shortest : 0;
    }
}

/// <summary>First usable opening including the approach and the time to open the node.
/// Wait measures time until the window opens, not time until arrival. A zero wait is available now.</summary>
internal readonly record struct NodeWindow(TimeSpan Wait, DateTimeOffset Closes)
{
    public static NodeWindow? Reachable(uint mask, DateTimeOffset now, double travelSeconds, DateTimeOffset? deferred = null)
    {
        mask &= Eorzea.AllHours;
        if (mask == Eorzea.AllHours) return new(deferred > now ? deferred.Value - now : TimeSpan.Zero, DateTimeOffset.MaxValue);
        if (mask == 0) return null;
        // Travel can overlap a confirmation wait. Opening the node cannot.
        var arrival = now.AddSeconds(travelSeconds);
        if (deferred > arrival) arrival = deferred.Value;
        arrival = arrival.AddSeconds(NodeChoice.OpeningSeconds);
        var hour = (long)Math.Floor(arrival.ToUnixTimeSeconds() / Eorzea.RealSecondsPerHour);
        bool IsOpen(long etHour) => (mask & (1u << (int)((etHour % 24 + 24) % 24))) != 0;
        // Find the opening of the interval containing arrival, or the next opening if arrival is during a gap.
        if (IsOpen(hour))
        {
            while (IsOpen(hour - 1)) hour--;
        }
        else
        {
            while (!IsOpen(hour)) hour++;
        }
        var opens = DateTimeOffset.UnixEpoch.AddSeconds(hour * Eorzea.RealSecondsPerHour);
        var ready = deferred > opens ? deferred.Value : opens;
        return new(ready > now ? ready - now : TimeSpan.Zero, opens + Eorzea.UpFor(mask, opens));
    }
}
