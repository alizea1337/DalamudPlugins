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
/// straight line stands in; where it knows there is no way (+infinity), that stop is left out on that side. Every walk is priced by the time
/// model the trip itself is planned with (Sprint, Jog), the hop by its measured time (<see cref="TripTimeModel.Link"/>). Ticked on the
/// framework thread; the answer stands once given.
/// </summary>
public sealed class AethernetAsk
{
    /// <summary>The map's times are waited for this long at most (the teleport choice's wait).</summary>
    public const double MapWait = TeleportAsk.MapWait;

    private readonly IReadOnlyList<AethernetStop> stops;
    private readonly Vector3 here;
    private readonly Vector3 goal;
    private readonly TripTimeModel times;
    private readonly bool mayMount;
    private readonly float hopSeconds;
    private readonly Task<IReadOnlyList<float?>?>? toGoal;
    private readonly Task<IReadOnlyList<float?>?>? toHere;
    private readonly CancellationTokenSource cancel = new();
    private readonly double until;
    private bool late;

    private AethernetAsk(IReadOnlyList<AethernetStop> stops, Vector3 here, Vector3 goal, TripTimeModel times, bool mayMount, float hopSeconds,
        Func<Vector3, IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>?>? estimate, double now)
    {
        this.stops = stops;
        this.here = here;
        this.goal = goal;
        this.times = times;
        this.mayMount = mayMount;
        this.hopSeconds = hopSeconds;
        until = now + MapWait;
        if (estimate == null) return;
        var crystals = stops.Select(s => s.At).ToList();
        try
        {
            toGoal = estimate(goal, crystals.Append(here).ToList(), cancel.Token);
            toHere = estimate(here, crystals, cancel.Token);
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException)
        {
            toGoal = toHere = null;
        }
    }

    /// <summary>
    /// Starts the choice for a trip from <paramref name="here"/> to <paramref name="goal"/> in a town whose aethernet has
    /// <paramref name="stops"/> (attuned or not). Null where no hop could save <see cref="AethernetChoice.MinSaving"/>, so nothing is asked:
    /// the straight walk takes less than a hop, what comes with it and the margin together, or no network has two stops.
    /// </summary>
    /// <param name="times">The time model the trip is planned with (Sprint ready or not, Jog on or not, the hop's measured time).</param>
    /// <param name="mayMount">The character may ride in the zone: the straight lines are ridden where they are long.</param>
    /// <param name="estimate">
    /// Asks the navigator for the map's times from each place to a goal, in order (null: no navigator that has maps). Its +infinity is "no
    /// way", its null "can't tell" (<see cref="MapTravelTimes.Estimate"/>).
    /// </param>
    public static AethernetAsk? Start(IReadOnlyList<AethernetStop> stops, Vector3 here, Vector3 goal, TripTimeModel times, bool mayMount,
        Func<Vector3, IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>?>? estimate, double now)
    {
        var hop = times.Link(LinkKind.Shard);
        if (!stops.GroupBy(s => s.Group).Any(g => g.Count() >= 2)) return null;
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
        if (toGoal is { IsCompleted: false } || toHere is { IsCompleted: false })
        {
            if (now < until) return null;
            late = true;
            cancel.Cancel();
        }
        var fromMap = Answer(toGoal, stops.Count + 1);
        var toMap = Answer(toHere, stops.Count);
        float? ToStop(AethernetStop s)
            => toMap?[IndexOf(s)] is { } seconds ? seconds : AethernetChoice.StraightToStop(here, s, times.Walked);
        TravelTime? FromStop(AethernetStop s)
            => fromMap?[IndexOf(s)] is { } seconds ? new TravelTime(seconds, TravelSource.Map)
                : new TravelTime(Straight(Across(s.At, goal), times, mayMount), TravelSource.Straight);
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
