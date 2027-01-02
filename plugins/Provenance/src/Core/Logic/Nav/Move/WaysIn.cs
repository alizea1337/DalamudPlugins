using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The ways into a zone from outside it, for the teleport choice to hold against the zone's own aetherytes (<see cref="WayOn"/>): a town's
/// aetheryte and its aethernet's gate to the fields.
/// </summary>
public static class WaysIn
{
    /// <summary>A town's streets are this much longer than the straight line to its aetheryte (a starting value).</summary>
    public const float Winding = 1.4f;

    /// <summary>A hop from the town's aetheryte to a stop in the goal's zone.</summary>
    /// <param name="toCrystal">For a character already in that town, its way to the aetheryte in yalms: no teleport is needed. Null: it teleports there.</param>
    public static WayOn ByHop(uint shard, TripTimeModel times, float? toCrystal)
        => new(shard, times.Link(LinkKind.Shard) + AethernetChoice.HopOverhead
            + (toCrystal is { } yalms ? times.Walked(yalms) * Winding - times.TeleportSeconds : 0));
}
