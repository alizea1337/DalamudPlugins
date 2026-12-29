using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The ways into a zone from outside it, for the teleport choice to hold against the zone's own aetherytes (<see cref="WayOn"/>): a town's
/// aetheryte and its aethernet's gate to the fields, or an aetheryte next door and the walk over the zone line.
/// </summary>
public static class WaysIn
{
    /// <summary>A walk over a zone line: the loading screen, and the wait at the line and after it (a starting value).</summary>
    public const float CrossingSeconds = 10f;

    /// <summary>A hop from the town's aetheryte to a stop in the goal's zone.</summary>
    /// <param name="toCrystal">For a character already in that town, its way to the aetheryte in yalms: no teleport is needed. Null: it teleports there.</param>
    public static WayOn ByHop(uint shard, TripTimeModel times, float? toCrystal)
        => new(shard, null, times.Link(LinkKind.Shard) + AethernetChoice.HopOverhead
            + (toCrystal is { } yalms ? times.Walked(yalms) * TravelTimes.Winding - times.TeleportSeconds : 0));

    /// <summary>Over one line, from each aetheryte of the zone next door that is known to have a way to it.</summary>
    /// <param name="toLine">The time from an aetheryte next door to the line.</param>
    public static IEnumerable<TeleportOption> OverLine(ZoneBorder line, IReadOnlyList<TeleportOption> nextDoor, Func<TeleportOption, TravelTime?> toLine)
    {
        foreach (var option in nextDoor)
            if (toLine(option) is { } time && float.IsFinite(time.Seconds))
                yield return option with { At = line.Arrival, Then = new WayOn(0, line, time.Seconds + CrossingSeconds) };
    }

    /// <summary>The hops, and the ways over each line once the times to it are known (a zone the table has no times for gives none).</summary>
    public static async Task<List<TeleportOption>> WithLines(IReadOnlyList<TeleportOption> hops,
        IReadOnlyList<(ZoneBorder Line, List<TeleportOption> NextDoor, Task<Func<TeleportOption, TravelTime?>?> ToLine)> walks)
    {
        var ways = new List<TeleportOption>(hops);
        foreach (var (line, nextDoor, toLine) in walks)
            if (await toLine.ConfigureAwait(false) is { } known) ways.AddRange(OverLine(line, nextDoor, known));
        return ways;
    }
}
