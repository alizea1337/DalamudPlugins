using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// The teleport choice as a trip asks it (<see cref="TeleportChoice"/>): for a goal in another zone, which aetheryte to teleport to; for a
/// goal in the zone the character is in, whether to teleport at all. The time from each aetheryte comes from the best source that answers
/// (<see cref="TravelTimes"/>): the zone's map (a real plan, asked of the navigator, which may first have to load the zone's saved map),
/// the shipped table (unpacked off the frame the first time a zone is asked for), the straight line. The map's times and the table are
/// waited for at most <see cref="MapWait"/> seconds, polled every frame (the frame never waits); then the choice is made with what has
/// come and the search still running is let go. Ticked on the framework thread; the answer stands once given.
/// </summary>
public sealed class TeleportAsk
{
    /// <summary>The map's times are waited for this long at most (a starting value: a big zone's saved map loads in about a second or two).</summary>
    public const double MapWait = 3;

    private readonly IReadOnlyList<TeleportOption> options;
    private readonly Vector3 goal;
    private readonly Vector3? here;
    private readonly TripTimeModel times;
    private readonly bool mayFly;
    private readonly bool mayMount;
    private readonly long? gilLeft;
    private readonly long? gilInBags;
    private readonly float teleportSeconds;
    private readonly Task<Func<TeleportOption, TravelTime?>?>? table;
    /// <summary>The places the map was asked about: the aetherytes with a known place, in order, then where the character stands (in the zone).</summary>
    private readonly List<TeleportOption> asked;
    private readonly Task<IReadOnlyList<float?>?>? mapTimes;
    private readonly CancellationTokenSource cancel = new();
    private readonly double until;
    private bool late, tableLate;

    private TeleportAsk(IReadOnlyList<TeleportOption> options, Vector3 goal, Vector3? here, TripTimeModel times, bool mayFly, long? gilLeft,
        Func<IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>?>? estimate, Task<Func<TeleportOption, TravelTime?>?>? table, double now,
        bool mayMount, long? gilInBags = null)
    {
        this.gilInBags = gilInBags;
        this.options = options;
        this.goal = goal;
        this.here = here;
        this.times = times;
        this.mayFly = mayFly;
        this.mayMount = mayMount;
        this.gilLeft = gilLeft;
        this.table = table;
        teleportSeconds = here == null ? times.TeleportSeconds : times.InZoneTeleportSeconds;
        asked = options.Where(o => o.At != null).ToList();
        until = now + MapWait;
        if (estimate == null) return;
        var froms = asked.Select(o => o.At!.Value).ToList();
        if (here is { } me) froms.Add(me);
        try { mapTimes = estimate(froms, cancel.Token); }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException) { mapTimes = null; }
    }

    /// <summary>For a goal in another zone: which of its unlocked aetherytes (<paramref name="options"/>) to teleport to.</summary>
    /// <param name="mayFly">The character may fly in the goal's zone (its flight is unlocked there): the times go by flight.</param>
    /// <param name="estimate">Asks the navigator for the map's times from each place, in order (null: no map to ask, or no navigator that has maps).</param>
    /// <param name="table">
    /// The shipped table's times from the zone's aetherytes, once its zone is unpacked (null, or a task ending in null: the table has no
    /// times for the zone, and the straight line stands in). Its times are ridden: the caller leaves it out where riding isn't allowed.
    /// </param>
    /// <param name="mayMount">The goal's zone allows riding (a town doesn't): the straight lines are walked where it doesn't.</param>
    /// <param name="gilInBags">The gil in the bags: an aetheryte it pays for goes before one it doesn't (null: not known).</param>
    /// <param name="gilLeft">What the run may still spend: only a way in from outside the zone is held to it, as the trip can do without.</param>
    public static TeleportAsk ToAnotherZone(IReadOnlyList<TeleportOption> options, Vector3 goal, TripTimeModel times, bool mayFly,
        Func<IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>?>? estimate, Task<Func<TeleportOption, TravelTime?>?>? table, double now,
        bool mayMount = true, long? gilInBags = null, long? gilLeft = null)
        => new(options, goal, null, times, mayFly, gilLeft, estimate, table, now, mayMount, gilInBags);

    /// <summary>
    /// For a goal in the zone the character is in (standing at <paramref name="here"/>): whether to teleport to one of its aetherytes, held
    /// to the run's gil limit (<paramref name="gilLeft"/>, null: none). Null where no teleport could save the 20 seconds, so nothing is asked:
    /// the straight line from here takes less than that and the teleport together (short trips, the gathering hops), no aetheryte stands
    /// nearer the goal than the character, or none is within the gil left.
    /// </summary>
    public static TeleportAsk? InThisZone(IReadOnlyList<TeleportOption> options, Vector3 here, Vector3 goal, TripTimeModel times, bool mayFly, long? gilLeft,
        Func<IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>?>? estimate, Task<Func<TeleportOption, TravelTime?>?>? table, double now,
        bool mayMount = true)
    {
        var away = Across(here, goal);
        if (TravelTimes.Straight(away, times, mayFly, mayMount) < TeleportChoice.InZoneSaving + times.InZoneTeleportSeconds) return null;
        if (!options.Any(o => o.At is { } at && Across(at, goal) < away && (gilLeft is not { } left || o.Fee <= left))) return null;
        return new(options, goal, here, times, mayFly, gilLeft, estimate, table, now, mayMount);
    }

    /// <summary>The choice, once made (null while it waits for the map's times).</summary>
    public TeleportPick? Pick { get; private set; }

    /// <summary>Before entering a zone, the saved map found no way from any unlocked crystal. A warning only:
    /// the live layout and available transport may differ. Missing positions or unanswered searches stay unknown.</summary>
    public bool NoMappedRoute { get; private set; }

    /// <summary>For the debug log: the choice, and whether the map's times and the table came in time.</summary>
    public string Line => (Pick?.Line ?? "teleport choice not made yet")
        + (late ? FormattableString.Invariant($" (the map didn't answer within {MapWait:0} s)") : "")
        + (tableLate ? FormattableString.Invariant($" (the table wasn't read within {MapWait:0} s)") : "");

    /// <summary>One frame: the choice once the map's times and the table are in or the wait is over; null while it waits.</summary>
    public TeleportPick? Tick(double now)
    {
        if (Pick != null) return Pick;
        if (mapTimes is { IsCompleted: false } || table is { IsCompleted: false })
        {
            if (now < until) return null;
            late = mapTimes is { IsCompleted: false };
            tableLate = table is { IsCompleted: false };
            if (late) cancel.Cancel();
        }
        // A result racing with cancellation may still inform this pick. Only a timely
        // answer can hold the player here for the no-route warning.
        var map = mapTimes is { IsCompletedSuccessfully: true, Result: { } answered } ? answered : null;
        NoMappedRoute = !late && now <= until && here == null && options.Count > 0 && asked.Count == options.Count
            && map?.Count == asked.Count && map.All(t => t == float.PositiveInfinity);
        // Never pay for a known dead end as a shortcut, or choose it ahead of a route the map found.
        // On entering another zone we still need a destination when the saved map found no route.
        var excludeBlocked = here != null || map?.Take(asked.Count).Any(t => t is { } time && float.IsFinite(time)) == true;
        Func<TeleportOption, TravelTime?>? fromMap = map == null ? null : o =>
        {
            var i = asked.IndexOf(o);
            if (i < 0 || i >= map.Count || map[i] is not { } s) return null;
            return float.IsFinite(s) || excludeBlocked && float.IsPositiveInfinity(s) ? new TravelTime(s, TravelSource.Map) : null;
        };
        var fromTable = table is { IsCompletedSuccessfully: true, Result: { } shipped } ? TravelTimes.TableAmong(options, shipped) : null;
        var known = TravelTimes.InOrder(fromMap, fromTable, TravelTimes.StraightTo(goal, times, mayFly, mayMount));
        // A way in from outside the zone is only an extra: taken where the map itself knows the way on from it, never by a straight line.
        Func<TeleportOption, TravelTime?> timeFrom = o => o.Then != null ? fromMap?.Invoke(o) : known(o);
        TravelTime? without = null;
        if (here is { } me)
        {
            // A real plan from here weighed against an aetheryte's straight line leans towards paying for a slower teleport: where any
            // aetheryte has only its straight line, the trip without a teleport goes by its straight line too.
            var even = !options.Any(o => timeFrom(o) is { Source: TravelSource.Straight });
            without = even && map is { Count: > 0 } && map.Count == asked.Count + 1 && map[^1] is { } w && float.IsFinite(w)
                ? new TravelTime(w, TravelSource.Map)
                : new TravelTime(TravelTimes.Straight(Across(me, goal), times, mayFly, mayMount), TravelSource.Straight);
        }
        Pick = TeleportChoice.Choose(options, timeFrom, teleportSeconds, without, gilLeft, gilInBags);
        return Pick;
    }

    /// <summary>The trip no longer needs the choice (cancelled, or a new trip): the map's search still running is let go.</summary>
    public void Cancel()
    {
        if (!cancel.IsCancellationRequested) cancel.Cancel();
    }

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
}
