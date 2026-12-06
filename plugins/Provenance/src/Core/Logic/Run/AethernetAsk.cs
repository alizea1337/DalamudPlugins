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
/// The aethernet hop choice as a trip inside a town asks it (<see cref="AethernetChoice"/>): the times from every stop and from where the
/// character stands to the goal come from the zone's map (a real plan, asked of the navigator) when it answers within
/// <see cref="MapWait"/> seconds, polled every frame (the frame never waits); the straight line stands in for the rest. The hop's own time
/// is the measured one (<see cref="TripTimeModel.Link"/>). Ticked on the framework thread; the answer stands once given.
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
    private readonly Task<IReadOnlyList<float?>?>? mapTimes;
    private readonly CancellationTokenSource cancel = new();
    private readonly double until;
    private bool late;

    private AethernetAsk(IReadOnlyList<AethernetStop> stops, Vector3 here, Vector3 goal, TripTimeModel times, bool mayMount, float hopSeconds,
        Func<IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>?>? estimate, double now)
    {
        this.stops = stops;
        this.here = here;
        this.goal = goal;
        this.times = times;
        this.mayMount = mayMount;
        this.hopSeconds = hopSeconds;
        until = now + MapWait;
        if (estimate == null) return;
        var froms = stops.Select(s => s.At).Append(here).ToList();
        try { mapTimes = estimate(froms, cancel.Token); }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException) { mapTimes = null; }
    }

    /// <summary>
    /// Starts the choice for a trip from <paramref name="here"/> to <paramref name="goal"/> in a town whose aethernet has
    /// <paramref name="stops"/> (attuned or not). Null where no hop could save <see cref="AethernetChoice.MinSaving"/>, so nothing is asked:
    /// the straight walk takes less than a hop and the margin together, or no network has two stops.
    /// </summary>
    /// <param name="mayMount">The character may ride in the zone: the straight lines are ridden where they are long.</param>
    /// <param name="estimate">Asks the navigator for the map's times from each place, in order (null: no navigator that has maps).</param>
    public static AethernetAsk? Start(IReadOnlyList<AethernetStop> stops, Vector3 here, Vector3 goal, TripTimeModel times, bool mayMount,
        Func<IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>?>? estimate, double now)
    {
        var hop = times.Link(LinkKind.Shard);
        if (!stops.GroupBy(s => s.Group).Any(g => g.Count() >= 2)) return null;
        if (Straight(Across(here, goal), times, mayMount) < hop + AethernetChoice.MinSaving) return null;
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
        if (mapTimes is { IsCompleted: false })
        {
            if (now < until) return null;
            late = true;
            cancel.Cancel();
        }
        var map = mapTimes is { IsCompletedSuccessfully: true, Result: { } answered } && answered.Count == stops.Count + 1 ? answered : null;
        TravelTime? FromStop(AethernetStop s)
        {
            var i = IndexOf(s);
            return map is not null && i >= 0 && map[i] is { } seconds ? new TravelTime(seconds, TravelSource.Map)
                : new TravelTime(Straight(Across(s.At, goal), times, mayMount), TravelSource.Straight);
        }
        TravelTime? mapWalk = map?[^1] is { } walk ? new TravelTime(walk, TravelSource.Map) : null;
        var straightWalk = new TravelTime(Straight(Across(here, goal), times, mayMount), TravelSource.Straight);
        Pick = AethernetChoice.Choose(stops, here, FromStop, mapWalk, straightWalk, hopSeconds, times.RunSpeed);
        return Pick;
    }

    /// <summary>The trip no longer needs the choice (cancelled, or a new trip): the map's search still running is let go.</summary>
    public void Cancel()
    {
        if (!cancel.IsCancellationRequested) cancel.Cancel();
    }

    private int IndexOf(AethernetStop stop)
    {
        for (var i = 0; i < stops.Count; i++)
            if (ReferenceEquals(stops[i], stop)) return i;
        return -1;
    }

    /// <summary>On foot in a town where riding isn't allowed; otherwise as the teleport choice's straight line (ridden when long, never flown).</summary>
    private static float Straight(float yalms, TripTimeModel times, bool mayMount)
        => mayMount ? TravelTimes.Straight(yalms, times, mayFly: false) : yalms / times.RunSpeed;

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
}
