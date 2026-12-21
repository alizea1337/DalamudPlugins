using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// A stop of a town's aethernet as the hop choice sees it: the game's <c>Aetheryte</c> row, its name (for the log), where its crystal
/// stands, its network (<c>AethernetGroup</c>: only stops of one network lead to each other), whether it is the town's main aetheryte (its
/// base is wide, so it is talked to from further off) and whether the character has attuned it. A stop only arrived at (a city's gate to the
/// fields) has no crystal to start from.
/// </summary>
public sealed record AethernetStop(uint Id, string Name, Vector3 At, uint Group, bool Main, bool Attuned, bool ArrivalOnly = false);

/// <summary>
/// One hop as the choice weighed it: from a stop to another, the whole way by it (the walk to the first stop, the hop and what comes with it,
/// the walk on from the second: <see cref="Exit"/>) and the trip without it, by the same source as <see cref="Exit"/>.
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
            var line = new StringBuilder(FormattableString.Invariant($"aethernet choice (a hop {HopSeconds:0.#} s and {AethernetChoice.HopOverhead:0.#} s round it): "));
            if (Best is { } b)
            {
                line.Append(FormattableString.Invariant(
                    $"{b.From.Name} > {b.To.Name} {b.Seconds:0} s ({TeleportPick.Name(b.Exit.Source)} on from {b.To.Name}) against walking {b.Without.Seconds:0} s ({TeleportPick.Name(b.Without.Source)})"));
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
/// Whether a trip inside a town takes its aethernet first, and between which stops: the walk to a stop, the hop (its measured time, from the
/// first word with the crystal to standing at the far stop) with <see cref="HopOverhead"/> for what that leaves out, and the walk on from the
/// stop it lands at, against walking all the way. A walk's time is the best known (the zone's map, else the straight line, priced as the trip
/// walks: Sprint, Jog); a stop the map finds no way from, or no way to, is left out. A stop's time from the map is weighed against the map's
/// walk, a straight line against the straight walk, so neither side is favoured by its source. A hop is taken only when it saves at least
/// <see cref="MinSaving"/> seconds (it is a loading screen, and its time varies from PC to PC). Only attuned stops are used (the aethernet
/// opens and lists only those); a quicker hop over one not attuned is named. Plain logic: the travel code hands in the stops and times and
/// acts on the answer.
/// </summary>
public static class AethernetChoice
{
    /// <summary>A hop must save at least this many seconds over walking (a starting value).</summary>
    public const float MinSaving = 5f;

    /// <summary>
    /// What a hop costs beyond its measured time (a starting value): stepping up to the crystal and the game's talk check, the map at the far
    /// stop being ready, the way on worked out again. With <see cref="MinSaving"/> it keeps the old rule's walks where the two are close
    /// (Limsa, Ul'dah, Gridania: a few hops in a hundred change either way, by straight lines, the starting 10 s and Sprint).
    /// </summary>
    public const float HopOverhead = 2f;

    /// <summary>
    /// A crystal is talked to from this far off: a main aetheryte's wide base, a shard on its plinth (the ranges the travel code walks to
    /// them within).
    /// </summary>
    public const float MainReach = 6f, ShardReach = 3.5f;

    /// <summary>The straight walk from <paramref name="here"/> to within a stop's reach (heights counted), at <paramref name="walked"/>.</summary>
    public static float StraightToStop(Vector3 here, AethernetStop stop, Func<float, float> walked)
        => walked(MathF.Max(0, Vector3.Distance(here, stop.At) - (stop.Main ? MainReach : ShardReach)));

    /// <summary>The choice where the walk on from a stop doesn't depend on the stop left from (see the other overload).</summary>
    public static AethernetPick Choose(IReadOnlyList<AethernetStop> stops, Func<AethernetStop, float?> toStop, Func<AethernetStop, TravelTime?> fromStop,
        TravelTime? mapWalk, TravelTime straightWalk, float hopSeconds)
        => Choose(stops, toStop, (_, to) => fromStop(to), mapWalk, straightWalk, hopSeconds);

    /// <param name="toStop">The time to walk to a stop's crystal from where the character stands; null or +infinity: it can't be got to.</param>
    /// <param name="fromStop">
    /// The time from the second stop (where the hop puts the character down) to the goal, having left from the first (Sprint used on the walk
    /// to the first isn't there again for the walk on); null or +infinity: no way from there.
    /// </param>
    /// <param name="mapWalk">The trip's time without a hop by the zone's map, when the map answered.</param>
    /// <param name="straightWalk">The trip's time without a hop in a straight line.</param>
    /// <param name="hopSeconds">A hop's time, from the first word with the crystal to standing at the far stop (measured, else the starting value).</param>
    public static AethernetPick Choose(IReadOnlyList<AethernetStop> stops, Func<AethernetStop, float?> toStop, Func<AethernetStop, AethernetStop, TravelTime?> fromStop,
        TravelTime? mapWalk, TravelTime straightWalk, float hopSeconds)
    {
        var entries = new float?[stops.Count];
        for (var i = 0; i < stops.Count; i++)
            entries[i] = toStop(stops[i]) is { } to && float.IsFinite(to) && to >= 0 ? to : null;
        TravelTime? Exit(int e, int x) => fromStop(stops[e], stops[x]) is { } t && float.IsFinite(t.Seconds) && t.Seconds >= 0 ? t : null;
        var walk = mapWalk is { } m && float.IsFinite(m.Seconds) ? m : (TravelTime?)null;
        var best = Best(stops, entries, Exit, walk, straightWalk, hopSeconds, attunedOnly: true);
        var hop = best is { Saving: >= MinSaving } ? best : null;
        var any = Best(stops, entries, Exit, walk, straightWalk, hopSeconds, attunedOnly: false);
        var missed = any is { Saving: >= MinSaving } && (!any.From.Attuned || !any.To.Attuned) && any.Saving - (hop?.Saving ?? 0) >= MinSaving ? any : null;
        return new AethernetPick(hop, best, missed, hopSeconds);
    }

    private static AethernetHop? Best(IReadOnlyList<AethernetStop> stops, float?[] entries, Func<int, int, TravelTime?> exits, TravelTime? mapWalk,
        TravelTime straightWalk, float hopSeconds, bool attunedOnly)
    {
        AethernetHop? best = null;
        for (var e = 0; e < stops.Count; e++)
        {
            var from = stops[e];
            if (from.ArrivalOnly || (attunedOnly && !from.Attuned) || entries[e] is not { } toCrystal) continue;
            for (var x = 0; x < stops.Count; x++)
            {
                var to = stops[x];
                if (x == e || to.Group != from.Group || (attunedOnly && !to.Attuned) || exits(e, x) is not { } exit) continue;
                var without = exit.Source == TravelSource.Map && mapWalk is { } map ? map : straightWalk;
                var hop = new AethernetHop(from, to, toCrystal + hopSeconds + HopOverhead + exit.Seconds, exit, without);
                if (best == null || hop.Saving > best.Saving) best = hop;
            }
        }
        return best;
    }
}
