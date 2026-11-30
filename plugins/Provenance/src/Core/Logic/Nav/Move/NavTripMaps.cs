using System;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>The zone's maps (<see cref="NavMaps"/>) as the trip planner asks them. Every wait is bounded.</summary>
public sealed class NavTripMaps : ITripMaps
{
    /// <summary>A path waits this long at most for its ground tiles.</summary>
    public static readonly TimeSpan WalkWait = TimeSpan.FromSeconds(20);
    /// <summary>A flight waits this long at most for the flight map (built after the tiles round the character).</summary>
    public static readonly TimeSpan FlightWait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(200);
    /// <summary>The ground under a free point's floor is looked for this far either side of it.</summary>
    private const float FloorSlack = 2.5f;

    private readonly NavMaps maps;

    public NavTripMaps(NavMaps maps) => this.maps = maps;

    public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel) => maps.FindPath(from, to, WalkWait, cancel);

    public async Task<NavStatus> FlightReady(CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var p = maps.Progress;
            switch (p.Phase)
            {
                case MapPhase.Off: return NavStatus.Off;
                case MapPhase.NotMapped or MapPhase.Failed: return NavStatus.NotMapped;
            }
            if (p.Phase is MapPhase.Building or MapPhase.Ready)
            {
                if (p.Flight == FlightState.NotHere) return NavStatus.NoFlightHere;
                if (p.Flight == FlightState.Failed) return NavStatus.NoFlightMap;
                if (maps.Air != null) return NavStatus.Ready;
            }
            if (clock.Elapsed >= FlightWait || cancel.IsCancellationRequested) return NavStatus.NotReady;
            try { await Task.Delay(Poll, cancel).ConfigureAwait(false); }
            catch (OperationCanceledException) { return NavStatus.NotReady; }
        }
    }

    public Vector3? Lift(Vector3 point, AirMode mode) => maps.Air is { } air && air.Snap(point, mode, out var free) ? free : null;

    public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from)
        => maps.Air is { } air && air.Snap(point, mode, from, out var free) ? free : null;

    public AirPath Fly(Vector3 from, Vector3 to, AirMode mode)
        => maps.Air is { } air ? air.Find(from, to, mode) : AirPath.None(AirReason.StartNotFree);

    public float? GroundUnder(Vector3 point, float depth)
    {
        // With a flight map: the floor of the free space the point is in, which is clear straight down by its making.
        if (maps.Air is { } air)
        {
            if (air.FloorUnder(point) is not { } floor || point.Y - floor > depth + air.Settings.Margin) return null;
            var at = maps.HeightAt(point.X, point.Z, floor, FloorSlack, walkOnly: true);
            return at.IsReady && at.Value is { } g && g <= point.Y ? g : null;
        }
        // Without one (it failed): the highest walkable ground below, a few yalms at a time.
        for (var below = 0f; below <= depth; below += 4f)
        {
            var at = maps.HeightAt(point.X, point.Z, point.Y - below - 2f, 2f, walkOnly: true);
            if (!at.IsReady) return null;
            if (at.Value is { } g && g <= point.Y) return g;
        }
        return null;
    }
}
