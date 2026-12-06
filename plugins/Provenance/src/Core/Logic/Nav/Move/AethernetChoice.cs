using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// A stop of a town's aethernet as the hop choice sees it: the game's <c>Aetheryte</c> row, its name (for the log), where its crystal
/// stands, its network (<c>AethernetGroup</c>: only stops of one network lead to each other), whether it is the town's main aetheryte (its
/// base is wide, so it is talked to from further off) and whether the character has attuned it.
/// </summary>
public sealed record AethernetStop(uint Id, string Name, Vector3 At, uint Group, bool Main, bool Attuned);

/// <summary>
/// One hop as the choice weighed it: from a stop to another, the whole way by it (the walk to the first stop, the hop, the walk on from
/// the second: <see cref="Exit"/>) and the trip without it, by the same source as <see cref="Exit"/>.
/// </summary>
public sealed record AethernetHop(AethernetStop From, AethernetStop To, float Seconds, TravelTime Exit, TravelTime Without)
{
    /// <summary>How much quicker the hop is than walking all the way (negative: slower).</summary>
    public float Saving => Without.Seconds - Seconds;
}

/// <summary>
/// What the hop choice came to: the hop to take (null: walk), the best hop between attuned stops (for the log when it isn't taken), and a
/// quicker hop that needs a stop the character hasn't attuned (named in the log, so the player can attune it).
/// </summary>
public sealed record AethernetPick(AethernetHop? Hop, AethernetHop? Best, AethernetHop? Unattuned, float HopSeconds)
{
    /// <summary>For the debug log: the hop's own time, the best hop against the walk (with their sources), the choice, and the hop missed.</summary>
    public string Line
    {
        get
        {
            var line = new StringBuilder(FormattableString.Invariant($"aethernet choice (a hop {HopSeconds:0.#} s): "));
            if (Best is { } b)
            {
                line.Append(FormattableString.Invariant(
                    $"{b.From.Name} > {b.To.Name} {b.Seconds:0} s against walking {b.Without.Seconds:0} s ({TeleportPick.Name(b.Without.Source)})"));
                line.Append(Hop != null ? " -> hop" : FormattableString.Invariant($", saves {b.Saving:0} s, under {AethernetChoice.MinSaving:0} -> walking"));
            }
            else line.Append("no hop between attuned stops -> walking");
            if (Unattuned is { } u)
            {
                var locked = !u.From.Attuned ? u.From : u.To;
                line.Append(FormattableString.Invariant(
                    $"; {locked.Name} would save {u.Saving - (Hop?.Saving ?? 0):0} s more ({u.From.Name} > {u.To.Name} {u.Seconds:0} s) but isn't attuned"));
            }
            return line.ToString();
        }
    }
}

/// <summary>
/// Whether a trip inside a town takes its aethernet first, and between which stops: the walk to a stop (the straight line, less the
/// crystal's reach), the hop (its measured time) and the walk on from the stop it lands at (the best time known: the zone's map, else the
/// straight line), against walking all the way. A stop's time from the map is weighed against the map's walk, a straight line against the
/// straight walk, so neither side is favoured by its source. A hop is taken only when it saves at least <see cref="MinSaving"/> seconds
/// (it is a loading screen, and its time varies from PC to PC). Only attuned stops are used (the aethernet opens and lists only those); a
/// quicker hop over one not attuned is named. Plain logic: the travel code hands in the stops and times and acts on the answer.
/// </summary>
public static class AethernetChoice
{
    /// <summary>A hop must save at least this many seconds over walking (a starting value).</summary>
    public const float MinSaving = 5f;

    /// <summary>
    /// A crystal is talked to from this far off: a main aetheryte's wide base, a shard on its plinth (the ranges the travel code walks to
    /// them within).
    /// </summary>
    public const float MainReach = 6f, ShardReach = 3.5f;

    /// <param name="fromStop">The time from a stop (where the hop puts the character down) to the goal, from the best source; null: none known.</param>
    /// <param name="mapWalk">The trip's time without a hop by the zone's map, when the map answered.</param>
    /// <param name="straightWalk">The trip's time without a hop in a straight line.</param>
    /// <param name="hopSeconds">A hop's time, from the first word with the crystal to standing at the far stop (measured, else the starting value).</param>
    /// <param name="runSpeed">The pace on foot, for the walk to the first stop.</param>
    public static AethernetPick Choose(IReadOnlyList<AethernetStop> stops, Vector3 here, Func<AethernetStop, TravelTime?> fromStop, TravelTime? mapWalk,
        TravelTime straightWalk, float hopSeconds, float runSpeed)
    {
        var exits = new TravelTime?[stops.Count];
        for (var i = 0; i < stops.Count; i++)
            exits[i] = fromStop(stops[i]) is { } t && float.IsFinite(t.Seconds) && t.Seconds >= 0 ? t : null;
        var best = Best(stops, exits, here, mapWalk, straightWalk, hopSeconds, runSpeed, attunedOnly: true);
        var hop = best is { Saving: >= MinSaving } ? best : null;
        var any = Best(stops, exits, here, mapWalk, straightWalk, hopSeconds, runSpeed, attunedOnly: false);
        var missed = any is { Saving: >= MinSaving } && (!any.From.Attuned || !any.To.Attuned) && any.Saving - (hop?.Saving ?? 0) >= MinSaving ? any : null;
        return new AethernetPick(hop, best, missed, hopSeconds);
    }

    private static AethernetHop? Best(IReadOnlyList<AethernetStop> stops, TravelTime?[] exits, Vector3 here, TravelTime? mapWalk, TravelTime straightWalk,
        float hopSeconds, float runSpeed, bool attunedOnly)
    {
        AethernetHop? best = null;
        for (var e = 0; e < stops.Count; e++)
        {
            var from = stops[e];
            if (attunedOnly && !from.Attuned) continue;
            var toCrystal = MathF.Max(0, Across(here, from.At) - (from.Main ? MainReach : ShardReach)) / MathF.Max(runSpeed, 0.1f);
            for (var x = 0; x < stops.Count; x++)
            {
                var to = stops[x];
                if (x == e || to.Group != from.Group || (attunedOnly && !to.Attuned) || exits[x] is not { } exit) continue;
                var without = exit.Source == TravelSource.Map && mapWalk is { } map ? map : straightWalk;
                var hop = new AethernetHop(from, to, toCrystal + hopSeconds + exit.Seconds, exit, without);
                if (best == null || hop.Saving > best.Saving) best = hop;
            }
        }
        return best;
    }

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
}
