using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace Provenance.Core.Logic.Diagnostics;

/// <summary>How a gather spot was called empty.</summary>
public enum EmptyHow
{
    /// <summary>The character landed on the spot and no node was there.</summary>
    Landed,

    /// <summary>The air check saw no node in the object table on the way (see <see cref="Gathering.AirCheck"/>).</summary>
    Air,
}

/// <summary>A gathering object in the object table near the character: its data id, how far, and whether it can be opened.</summary>
public readonly record struct NearbyNode(uint DataId, float Distance, bool Targetable);

/// <summary>
/// What was known when a gather spot was called empty, for the bug report. Ids, positions and numbers only:
/// no names of any kind.
/// </summary>
/// <param name="Window">Null: the node has no timed window. Otherwise whether it was open, and for how long.</param>
public sealed record EmptySpotEvent(
    EmptyHow How, uint Territory, uint ItemId, uint PointBase,
    Vector3 Me, Vector3 Spot, IReadOnlyList<Vector3> KnownSpots,
    IReadOnlyList<NearbyNode> Nearby, double EorzeaHour, uint Weather,
    (bool Open, TimeSpan? Age)? Window, string Job, int Level);

/// <summary>The last few empty-spot events of the run, newest last, and how each reads as one report line.</summary>
public sealed class EmptySpotLog(int capacity = EmptySpotLog.DefaultCapacity)
{
    public const int DefaultCapacity = 8;

    /// <summary>The nearest gathering objects listed per event.</summary>
    public const int MaxNearby = 5;

    /// <summary>The spot positions listed per event.</summary>
    public const int MaxSpots = 6;

    private readonly Queue<EmptySpotEvent> events = new();

    public int Count => events.Count;

    public void Add(EmptySpotEvent e)
    {
        events.Enqueue(e);
        while (events.Count > capacity) events.Dequeue();
    }

    /// <summary>Forgets every event: a new run reports its own empty spots only.</summary>
    public void Clear() => events.Clear();

    /// <summary>One line per event, oldest first; nothing when there are none.</summary>
    public IReadOnlyList<string> Lines() => events.Select(Format).ToList();

    public static string Format(EmptySpotEvent e)
    {
        var c = CultureInfo.InvariantCulture;
        string P(Vector3 v) => string.Create(c, $"{v.X:0.0},{v.Y:0.0},{v.Z:0.0}");
        var hour = (int)e.EorzeaHour;
        var minute = (int)((e.EorzeaHour - hour) * 60);
        var known = e.KnownSpots.Take(MaxSpots).Select(P).ToList();
        var nearby = e.Nearby.OrderBy(n => n.Distance).Take(MaxNearby)
            .Select(n => string.Create(c, $"{n.DataId}@{n.Distance:0.0}{(n.Targetable ? "t" : "x")}"));
        var window = e.Window is { } w
            ? w.Open ? string.Create(c, $"open {w.Age?.TotalSeconds ?? 0:0}s") : "closed"
            : "none";
        return string.Create(c, $"{e.How.ToString().ToLowerInvariant()} territory {e.Territory} item {e.ItemId} base {e.PointBase}; me {P(e.Me)}, spot {P(e.Spot)}"
            + $" (known {(known.Count == 0 ? "-" : string.Join(" ", known))}); near {(e.Nearby.Count == 0 ? "-" : string.Join(" ", nearby))}"
            + $"; eorzea {hour:00}:{minute:00}, weather {e.Weather}, window {window}; {e.Job} {e.Level}");
    }
}
