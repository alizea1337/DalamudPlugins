using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>Where a travel time from an aetheryte to a goal came from, best first (the debug log's names: never rename).</summary>
public enum TravelSource
{
    /// <summary>A real plan on the zone's saved map (or its live one), by the planner's time model.</summary>
    Map,
    /// <summary>The travel-time table shipped with the plugin, built by the lab tool from the game's files.</summary>
    Table,
    /// <summary>The straight line at the speed assumed for the zone.</summary>
    Straight,
}

/// <summary>How long a trip from one place to the goal takes (seconds), and where that came from.</summary>
public readonly record struct TravelTime(float Seconds, TravelSource Source);

/// <summary>An aetheryte a teleport may go to: the game's id, its name (for the log), where it stands (null: not known) and its price now.</summary>
/// <param name="ByTicket">An Aetheryte Ticket pays that price, not gil (<see cref="TeleportPayment"/>).</param>
public sealed record TeleportOption(uint Id, string Name, Vector3? At, long Gil, bool ByTicket = false)
{
    /// <summary>The gil that goes: what a gil limit and the bags are held against.</summary>
    public long Fee => ByTicket ? 0 : Gil;

    /// <summary>Set where it leads into the goal's zone from outside it: what comes between it and <see cref="At"/>, where the character then comes out.</summary>
    public WayOn? Then { get; init; }
}

/// <summary>
/// The way on from an aetheryte outside the goal's zone: by a town's aethernet to a stop in it (<paramref name="Shard"/>, a gate to the fields),
/// or on foot over a zone line (<paramref name="Line"/>). <paramref name="Seconds"/>: from standing at the aetheryte to coming out in the
/// goal's zone; less than nothing where the character stands in that town already and saves the teleport.
/// </summary>
public sealed record WayOn(uint Shard, ZoneBorder? Line, float Seconds)
{
    /// <summary>
    /// What it has to save over the quickest way by the zone's own aetherytes: a hop is one more loading screen, a line a walk through
    /// another zone that no map was asked about.
    /// </summary>
    public float MustSave => Line == null ? 5f : 15f;
}

/// <summary>
/// One aetheryte as the choice saw it: the time from it to the goal (null: none known), the whole way by it (the teleport and that time)
/// and why it was left out (null: it could be taken).
/// </summary>
public sealed record TeleportConsidered(TeleportOption Option, TravelTime? Time, float? Seconds, string? LeftOut);

/// <summary>What the teleport choice came to: the aetheryte (null: none), and each one as it was weighed, for the debug log (<see cref="Line"/>).</summary>
public sealed record TeleportPick(TeleportOption? Chosen, IReadOnlyList<TeleportConsidered> Considered, float TeleportSeconds, TravelTime? Without,
    long? GilLeft)
{
    /// <summary>
    /// For the debug log: where the choice was made (another zone, or this one with the time without a teleport and the gil left), each
    /// aetheryte with its time, source and price (and why it was left out), and the choice.
    /// </summary>
    public string Line
    {
        get
        {
            var line = new StringBuilder(Without is { } w
                ? FormattableString.Invariant($"teleport choice in this zone (without a teleport {w.Seconds:0} s, {Name(w.Source)}; a teleport {TeleportSeconds:0.#} s{(GilLeft is { } g ? $"; {g} gil left" : "")}): ")
                : FormattableString.Invariant($"teleport choice for another zone (a teleport {TeleportSeconds:0.#} s): "));
            line.Append(string.Join("; ", Considered.Select(c => c.Seconds is { } s && c.Time is { } t
                ? FormattableString.Invariant($"{c.Option.Name} {s:0} s ({Name(t.Source)}, {Price(c.Option)}){(c.LeftOut != null ? ", " + c.LeftOut : "")}")
                : FormattableString.Invariant($"{c.Option.Name} ({Price(c.Option)}, {c.LeftOut})"))));
            line.Append(Chosen != null ? $" -> {Chosen.Name}" : Without != null ? " -> none, the trip goes on without a teleport" : " -> none");
            return line.ToString();
        }
    }

    private static string Price(TeleportOption option) => FormattableString.Invariant($"{option.Gil} gil{(option.ByTicket ? " by ticket" : "")}");

    /// <summary>A source's name in the log.</summary>
    public static string Name(TravelSource source) => source switch
    {
        TravelSource.Map => "map",
        TravelSource.Table => "table",
        _ => "straight",
    };
}

/// <summary>
/// Which aetheryte a teleport goes to, or none (the owner's design): the quickest way to the goal wins, the teleport's own time and the time
/// from the aetheryte (<see cref="TravelTimes"/>); within <see cref="CheaperWithin"/> seconds of it the cheaper aetheryte, one paid in gil
/// before one a ticket pays (the player's own allowance in the game says from which price on a ticket is worth it). No draw: a teleport
/// costs gil. Inside the zone the character is in (the trip's time without a teleport given), an aetheryte is taken only when its way
/// saves at least <see cref="InZoneSaving"/> seconds and the run's gil limit allows its price. Plain logic: the travel code hands in the
/// aetherytes, the times and the limit and acts on the answer.
/// </summary>
public static class TeleportChoice
{
    /// <summary>Within this many seconds of the quickest, the cheaper aetheryte is taken (the owner's 5 seconds).</summary>
    public const float CheaperWithin = 5f;

    /// <summary>Inside the current zone a teleport must save at least this many seconds over the trip without one (the owner's 20).</summary>
    public const float InZoneSaving = 20f;

    /// <summary>The aetheryte to teleport to, or none.</summary>
    /// <param name="timeFrom">The time from an aetheryte to the goal, from the best source that answers; null: none known.</param>
    /// <param name="teleportSeconds">A teleport's time from its cast to standing at the aetheryte (within the zone or to another, as measured).</param>
    /// <param name="without">For the zone the character is in: the trip's time without a teleport. Null: the goal is in another zone.</param>
    /// <param name="gilLeft">What the run may still spend under its gil limit (null: no limit). Only an in-zone teleport is held to it.</param>
    /// <param name="gilInBags">
    /// For another zone, the gil in the bags (null: not known): an aetheryte whose price it covers goes before one it doesn't. Where it covers
    /// none the choice stands as without it: an Aetheryte Ticket may still pay.
    /// </param>
    public static TeleportPick Choose(IReadOnlyList<TeleportOption> options, Func<TeleportOption, TravelTime?> timeFrom, float teleportSeconds,
        TravelTime? without = null, long? gilLeft = null, long? gilInBags = null)
    {
        var considered = new List<TeleportConsidered>(options.Count);
        foreach (var option in options)
        {
            if (timeFrom(option) is not { } time)
            {
                considered.Add(new TeleportConsidered(option, null, null, "no travel time known"));
                continue;
            }
            // The shipped table knows there is no way on the ground from this aetheryte to the goal (its ground is another aetheryte's).
            if (!float.IsFinite(time.Seconds))
            {
                considered.Add(new TeleportConsidered(option, time, null, $"no way from there ({TeleportPick.Name(time.Source)})"));
                continue;
            }
            var seconds = teleportSeconds + time.Seconds + (option.Then?.Seconds ?? 0);
            string? leftOut = null;
            if (without is { } w)
            {
                if (gilLeft is { } left && option.Fee > left) leftOut = FormattableString.Invariant($"costs more than the {left} gil left");
                else if (seconds > w.Seconds - InZoneSaving) leftOut = FormattableString.Invariant($"saves {w.Seconds - seconds:0} s, under {InZoneSaving:0}");
            }
            considered.Add(new TeleportConsidered(option, time, seconds, leftOut));
        }
        if (without == null && gilInBags is { } bags && considered.Any(c => c.Seconds != null && c.Option.Fee <= bags))
            for (var i = 0; i < considered.Count; i++)
                if (considered[i] is { Seconds: not null } c && c.Option.Fee > bags)
                    considered[i] = c with { LeftOut = FormattableString.Invariant($"costs more than the {bags} gil in the bags") };
        LeaveOutWaysOn(considered);
        var open = considered.Where(c => c.Seconds != null && c.LeftOut == null).ToList();
        TeleportOption? chosen = null;
        if (open.Count > 0)
        {
            var quickest = open.Min(c => c.Seconds!.Value);
            chosen = open.Where(c => c.Seconds!.Value <= quickest + CheaperWithin).OrderBy(c => c.Option.ByTicket).ThenBy(c => c.Option.Fee).ThenBy(c => c.Seconds)
                .First().Option;
        }
        // Another zone with no time known for any aetheryte: the cheapest, as before there were times (the trip can't get there otherwise).
        else if (without == null && options.Count > 0 && considered.All(c => c.Time == null || c.Option.Then != null)) chosen = options.Where(o => o.Then == null).MinBy(o => o.Gil);
        return new TeleportPick(chosen, considered, teleportSeconds, without, without != null ? gilLeft : null);
    }

    /// <summary>
    /// The ways in from outside the zone that don't save enough over the quickest by its own aetherytes (<see cref="WayOn.MustSave"/>): all
    /// of them where no time is known from an aetheryte of its own. Where the zone has none of its own the hops need save nothing, and a
    /// line is held against the quickest hop.
    /// </summary>
    private static void LeaveOutWaysOn(List<TeleportConsidered> considered)
    {
        var own = considered.Where(c => c.Option.Then == null).ToList();
        for (var i = 0; i < considered.Count; i++)
        {
            if (considered[i] is not { Seconds: { } seconds, LeftOut: null, Option.Then: { } then } way) continue;
            var against = own.Count > 0 ? own : then.Line == null ? [] : considered.Where(c => c.Option.Then is { Line: null }).ToList();
            if (against.Count == 0) continue;
            string? why = null;
            if (against.All(c => c.Time == null)) why = "no travel time known by the usual way";
            else
            {
                var usual = against.Where(c => c.LeftOut == null && c.Seconds != null).Select(c => c.Seconds!.Value).DefaultIfEmpty(float.PositiveInfinity).Min();
                if (seconds > usual - then.MustSave) why = FormattableString.Invariant($"saves {usual - seconds:0} s, under {then.MustSave:0}");
            }
            if (why != null) considered[i] = way with { LeftOut = why };
        }
    }

    /// <summary>
    /// Where the rescue within the zone teleports to: the aetheryte nearest the goal across, leaving out those the shipped table knows have
    /// no way to it (<see cref="TravelTimes.TableAmong"/>; <paramref name="table"/> null: no table) and those that cost more than
    /// <paramref name="spendable"/> gil. Null where none is left.
    /// </summary>
    public static TeleportOption? Rescue(IReadOnlyList<TeleportOption> options, Vector3 goal, Func<TeleportOption, TravelTime?>? table, long spendable)
    {
        return options.Where(o => o.Fee <= spendable && !NoWay(o, options, table))
            .MinBy(o => o.At is { } at ? TravelTimes.Across(at, goal) : float.MaxValue);
    }

    /// <summary>Whether the shipped table knows that no way leads from <paramref name="option"/> to the goal (<see cref="TravelTimes.TableAmong"/>; <paramref name="table"/> null: no table).</summary>
    public static bool NoWay(TeleportOption option, IReadOnlyList<TeleportOption> options, Func<TeleportOption, TravelTime?>? table)
        => table != null && TravelTimes.TableAmong(options, table)(option) is { } time && !float.IsFinite(time.Seconds);
}

/// <summary>The time from an aetheryte to a goal, from its sources in order (<see cref="TravelSource"/>).</summary>
public static class TravelTimes
{
    /// <summary>The first source that answers, in the order given (the saved map, the shipped table, the straight line); null when none does.</summary>
    public static Func<TeleportOption, TravelTime?> InOrder(params Func<TeleportOption, TravelTime?>?[] sources)
        => option =>
        {
            foreach (var source in sources)
                if (source?.Invoke(option) is { } time) return time;
            return null;
        };

    /// <summary>
    /// The shipped table's times as the choice takes them: its "no way from there" (+infinity) only where another of
    /// <paramref name="options"/> (the unlocked aetherytes) has a time in it, so the goal's ground is known to be that one's; otherwise it is
    /// unknown (null: the straight line stands in). The table's no-way can be wrong on its own: its cells can't tell two ground levels
    /// apart, the goal's place is a guess, and a locked aetheryte's ground (or a lift, a ferry) may be what lies next to the goal.
    /// </summary>
    public static Func<TeleportOption, TravelTime?> TableAmong(IReadOnlyList<TeleportOption> options, Func<TeleportOption, TravelTime?> table)
    {
        var known = options.Any(o => table(o) is { } t && float.IsFinite(t.Seconds));
        return option => table(option) is { } time && (known || float.IsFinite(time.Seconds)) ? time : null;
    }

    /// <summary>The straight line from an aetheryte (across: the height of a map marker isn't known) to <paramref name="goal"/>.</summary>
    public static Func<TeleportOption, TravelTime?> StraightTo(Vector3 goal, TripTimeModel times, bool mayFly, bool mayMount = true)
        => option => option.At is { } at
            ? new TravelTime(Straight(Across(at, goal), times, mayFly, mayMount) * (option.Then != null && !mayFly ? Winding : 1), TravelSource.Straight) : null;

    /// <summary>
    /// On the ground a way is this much longer than its straight line (a starting value): counted for the ways in from outside the zone,
    /// which nothing has measured, as they are held against its aetherytes' measured ones.
    /// </summary>
    public const float Winding = 1.4f;

    /// <summary>
    /// A trip of <paramref name="yalms"/> in a straight line, by the time model: on foot under <see cref="TripPlanner.RideFrom"/> or where riding
    /// isn't allowed (<paramref name="mayMount"/> false: a town; <see cref="TripTimeModel.Walked"/>), else mounted and flown (with the take-off
    /// and the landing) where the character may fly in that zone, ridden where not.
    /// </summary>
    public static float Straight(float yalms, TripTimeModel times, bool mayFly, bool mayMount = true)
    {
        if (!mayMount || yalms < TripPlanner.RideFrom) return times.Walked(yalms);
        return times.MountSeconds + (mayFly ? times.TakeOffSeconds + times.LandSeconds + yalms / times.FlySpeed : yalms / times.RideSpeed);
    }

    internal static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
}
