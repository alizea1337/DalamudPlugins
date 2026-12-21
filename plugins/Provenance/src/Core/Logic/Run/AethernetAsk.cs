using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// The aethernet hop choice as a trip inside a town asks it (<see cref="AethernetChoice"/>). The zone's map (real plans, asked of the
/// navigator) is asked twice: from every stop and from where the character stands to the goal, and from every stop to the character (the
/// walk to a crystal, walked the other way). Its answers are waited for at most <see cref="MapWait"/> seconds, polled every frame (the frame
/// never waits). Where the map can't tell (a crystal whose base keeps the ground further off than the map looks, ground not built yet) the
/// straight line stands in; where it knows there is no way (+infinity), that stop is left out on that side. A crystal already in reach costs
/// no walk, whatever the map says. Every walk is priced by the time model the trip itself is planned with (Sprint, Jog), Sprint only once:
/// a walk to the first crystal long enough to press it leaves the walk on from the second stop jogged, unless a minute (its recast) lies
/// between them. The hop costs its measured time (<see cref="TripTimeModel.Link"/>). Ticked on the framework thread; the answer stands once
/// given.
/// </summary>
public sealed class AethernetAsk
{
    /// <summary>The map's times are waited for this long at most (the teleport choice's wait).</summary>
    public const double MapWait = TeleportAsk.MapWait;

    /// <summary>Sprint's recast: pressed on the walk to the first crystal, it is ready again for the walk on only this long after (seconds).</summary>
    public const float SprintRecast = 60f;

    private readonly IReadOnlyList<AethernetStop> stops;
    private readonly Vector3 here;
    private readonly Vector3 goal;
    private readonly TripTimeModel times;
    /// <summary>The model for a walk after Sprint was used: jogged (the game grants Jog when Sprint runs out), no Sprint.</summary>
    private readonly TripTimeModel jogged;
    private readonly bool mayMount;
    private readonly float hopSeconds;
    private readonly Task<IReadOnlyList<float?>?>? toGoal;
    private readonly Task<IReadOnlyList<float?>?>? toHere;
    private readonly Task<IReadOnlyList<float?>?>? toGoalJogged;
    private readonly CancellationTokenSource cancel = new();
    private readonly double until;
    private bool late;

    private AethernetAsk(IReadOnlyList<AethernetStop> stops, Vector3 here, Vector3 goal, TripTimeModel times, bool mayMount, float hopSeconds,
        Func<Vector3, IReadOnlyList<Vector3>, TripTimeModel, CancellationToken, Task<IReadOnlyList<float?>?>?>? estimate, double now)
    {
        this.stops = stops;
        this.here = here;
        this.goal = goal;
        this.times = times;
        jogged = times with { SprintSeconds = 0, Jogging = times.Jogging || times.SprintSeconds > 0 };
        this.mayMount = mayMount;
        this.hopSeconds = hopSeconds;
        until = now + MapWait;
        if (estimate == null) return;
        var crystals = stops.Select(s => s.At).ToList();
        try
        {
            toGoal = estimate(goal, crystals.Append(here).ToList(), times, cancel.Token);
            toHere = estimate(here, crystals, times, cancel.Token);
            // The walks on after a walk to a crystal that used Sprint: asked again, jogged (only where some crystal is that far).
            if (stops.Any(SprintsTo)) toGoalJogged = estimate(goal, crystals, jogged, cancel.Token);
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
            toGoal = toHere = toGoalJogged = null;
        }
    }

    /// <summary>
    /// Starts the choice for a trip from <paramref name="here"/> to <paramref name="goal"/> in a town whose aethernet has
    /// <paramref name="stops"/> (attuned or not). Null where no hop could save <see cref="AethernetChoice.MinSaving"/>, so nothing is asked:
    /// the straight walk takes less than a hop, what comes with it and the margin together, or no network has two stops, one of them with a crystal.
    /// </summary>
    /// <param name="times">The time model the trip is planned with (Sprint ready or not, Jog on or not, the hop's measured time).</param>
    /// <param name="mayMount">The character may ride in the zone: the straight lines are ridden where they are long.</param>
    /// <param name="estimate">
    /// Asks the navigator for the map's times from each place to a goal, in order, planned with the time model given (null: no navigator
    /// that has maps). Its +infinity is "no way", its null "can't tell" (<see cref="MapTravelTimes.Estimate"/>).
    /// </param>
    public static AethernetAsk? Start(IReadOnlyList<AethernetStop> stops, Vector3 here, Vector3 goal, TripTimeModel times, bool mayMount,
        Func<Vector3, IReadOnlyList<Vector3>, TripTimeModel, CancellationToken, Task<IReadOnlyList<float?>?>?>? estimate, double now)
    {
        var hop = times.Link(LinkKind.Shard);
        if (!stops.GroupBy(s => s.Group).Any(g => g.Count() >= 2 && g.Any(s => !s.ArrivalOnly))) return null;
        if (Straight(Across(here, goal), times, mayMount) < hop + AethernetChoice.HopOverhead + AethernetChoice.MinSaving) return null;
        return new AethernetAsk(stops, here, goal, times, mayMount, hop, estimate, now);
    }

    /// <summary>The choice, once made (null while it waits for the map's times).</summary>
    public AethernetPick? Pick { get; private set; }

    /// <summary>For the debug log: the choice, and whether the map's times came in time.</summary>
    public string Line => (Pick?.Line ?? "aethernet choice not made yet")
        + (late ? FormattableString.Invariant($" (the map didn't answer within {MapWait:0} s)") : "");

    /// <summary>One frame: the choice once the map's times are in or the wait is over; null while it waits.</summary>
    public AethernetPick? Tick(double now)
    {
        if (Pick != null) return Pick;
        if (toGoal is { IsCompleted: false } || toHere is { IsCompleted: false } || toGoalJogged is { IsCompleted: false })
        {
            if (now < until) return null;
            late = true;
            cancel.Cancel();
        }
        var fromMap = Answer(toGoal, stops.Count + 1);
        var fromMapJogged = Answer(toGoalJogged, stops.Count);
        var toMap = Answer(toHere, stops.Count);
        float? ToStop(AethernetStop s)
        {
            // In reach already: nothing to walk, whatever the map makes of the crystal's base.
            var straight = AethernetChoice.StraightToStop(here, s, times.Walked);
            if (straight <= 0) return 0;
            return toMap?[IndexOf(s)] is { } seconds ? seconds : straight;
        }
        TravelTime? FromStop(AethernetStop from, AethernetStop to)
        {
            var sprintLeft = !SprintsTo(from) || ToStop(from) is { } walk && walk + hopSeconds + AethernetChoice.HopOverhead >= SprintRecast;
            var model = sprintLeft ? times : jogged;
            return (sprintLeft ? fromMap : fromMapJogged)?[IndexOf(to)] is { } seconds ? new TravelTime(seconds, TravelSource.Map)
                : new TravelTime(Straight(Across(to.At, goal), model, mayMount), TravelSource.Straight);
        }
        TravelTime? mapWalk = fromMap?[^1] is { } walk ? new TravelTime(walk, TravelSource.Map) : null;
        var straightWalk = new TravelTime(Straight(Across(here, goal), times, mayMount), TravelSource.Straight);
        Pick = AethernetChoice.Choose(stops, ToStop, FromStop, mapWalk, straightWalk, hopSeconds);
        return Pick;
    }

    /// <summary>The trip no longer needs the choice (cancelled, or a new trip): the map's search still running is let go.</summary>
    public void Cancel()
    {
        if (!cancel.IsCancellationRequested) cancel.Cancel();
    }

    /// <summary>The walk to this crystal is long enough for the trip to press Sprint on it (when it is ready).</summary>
    private bool SprintsTo(AethernetStop stop)
        => times.SprintSeconds > 0 && Vector3.Distance(here, stop.At) - (stop.Main ? AethernetChoice.MainReach : AethernetChoice.ShardReach) >= Trip.SprintFrom;

    private static IReadOnlyList<float?>? Answer(Task<IReadOnlyList<float?>?>? asked, int count)
        => asked is { IsCompletedSuccessfully: true, Result: { } answered } && answered.Count == count ? answered : null;

    private int IndexOf(AethernetStop stop)
    {
        for (var i = 0; i < stops.Count; i++)
            if (ReferenceEquals(stops[i], stop)) return i;
        throw new ArgumentException("not one of the stops asked about", nameof(stop));
    }

    /// <summary>The straight line as the trip goes it: on foot (Sprint, Jog) in a town where riding isn't allowed, else ridden when long, never flown.</summary>
    private static float Straight(float yalms, TripTimeModel times, bool mayMount) => TravelTimes.Straight(yalms, times, mayFly: false, mayMount);

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
}
