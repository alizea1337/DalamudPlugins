using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// How a flight from the ground sets off where the flight map has no free air over the character (its columns are wide, and something stands
/// close by): straight up, or on the move, where the game's own collision shows room for a mount's body all along, else as the map has it.
/// </summary>
public class NavFlightStartTests
{
    private static readonly Vector3 Start = Vector3.Zero, Goal = new(-200, 0, 0);

    /// <summary>
    /// Open ground at height 0 with a rock close beside the character. The flight map knows no free air within three yalms of the rock and
    /// sets off over <see cref="Aside"/>, up, and then back over the character.
    /// </summary>
    private sealed class BesideARock : ITripMaps
    {
        public static readonly Vector3 Aside = new(1.6f, 2, -1.2f);
        public readonly List<Box3> Solid = [new(new Vector3(-3, 0, 1.2f), new Vector3(3, 2, 6))];
        public bool Ground = true;
        public float Climb = 12, GroundEnds = float.NegativeInfinity;

        public bool Hits(Vector3 a, Vector3 b) => Solid.Any(s => s.IntersectsSegment(a, b)) || MathF.Min(a.Y, b.Y) < 0;
        private static bool Free(Vector3 p) => p.Y >= 1.5f && (p == Aside || MathF.Abs(p.X) > 6 || p.Y > 8);

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, new GroundPath(PathEnd.Complete, [from, to], polygons: 2)));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);
        public Vector3? Lift(Vector3 point, AirMode mode) => Free(point) ? point : MathF.Abs(point.X) > 6 ? point with { Y = 1.5f } : Aside;
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => Lift(point, mode);
        public AirPath Fly(Vector3 start, Vector3 to, AirMode mode)
            => new(AirEnd.Complete, AirReason.None,
                [.. new[] { start, start with { Y = Climb }, new(-30, Climb + 4, 0), to }.Select(p => new AirPoint(p, AirMedium.Air))], 230, 4);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, 0f);
        public bool? SmallIsland(Vector3 point) => false;
        public bool AirTurnClear(Vector3 from, Vector3 to) => Free(from) && Free(to) && !Hits(from, to);
        public WallRoom? WallDistance(Vector3 point, float reach) => Ground && point.X > GroundEnds ? new WallRoom(point with { Y = 0 }, reach) : null;
        public bool GroundTurnClear(Vector3 from, Vector3 to) => Ground;
    }

    private static TripRequest Asked => new(Start, Goal, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: false, Diving: false) { ExactLanding = true };

    private static TripLeg Flown(BesideARock maps)
    {
        var plan = TripPlanner.Plan(maps, Asked, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Null(plan.Failure);
        Assert.Equal(BesideARock.Aside, plan.Legs[0].Points[1]);
        var ready = plan.CheckDeparture(Asked, maps.Hits, out var walk);
        Assert.Null(ready.Failure);
        Assert.Null(walk);
        Assert.Empty(ready.Legs[0].Starts);
        return ready.Legs[0];
    }

    [Fact]
    public void AFlightFromBesideARockSetsOffStraightUpWhereTheGameShowsRoom()
    {
        var flight = Flown(new BesideARock { Ground = false });
        Assert.Null(flight.Ramp);
        Assert.InRange(MathF.Abs(flight.Points[1].X) + MathF.Abs(flight.Points[1].Z), 0, 0.01f);
        Assert.InRange(flight.Points[1].Y, 2, 5);
        // And on from there, never back over where it stood.
        Assert.True(flight.Points[2].X < 0);
        Assert.Equal(new Vector3(-200, TripPlanner.Hover, 0), flight.Points[^1]);
    }

    [Theory]
    // A branch over the character, a trunk that the thin line up would miss by 0.7, and a pole beside the way on; a cliff a mount facing it
    // would be carried against while it comes round, and a rock's narrow tip up into the way on.
    [InlineData(-1, 3, -1, 1, 3.4f, 1)]
    [InlineData(0.7f, 0, -0.2f, 1, 20, 0.2f)]
    [InlineData(-5, 0, -1, -4.6f, 20, -0.6f)]
    [InlineData(-3, 0, 2, 3, 20, 3)]
    [InlineData(-4.7f, 0, 0.4f, -4.6f, 6, 0.55f)]
    public void ItSetsOffAsideAsBeforeWhereAMountsBodyWouldTouchSomething(float x, float y, float z, float x2, float y2, float z2)
    {
        var maps = new BesideARock { Ground = false };
        maps.Solid.Add(new Box3(new Vector3(x, y, z), new Vector3(x2, y2, z2)));
        Assert.Equal(BesideARock.Aside, Flown(maps).Points[1]);
    }

    [Fact]
    public void AMountSetsOffOnTheMoveWhereTheGroundGoesOnAndTheGameShowsRoom()
    {
        var flight = Flown(new BesideARock());
        Assert.NotNull(flight.Ramp);
        // Along the ground first, then up on the way it flies.
        Assert.True(flight.Points[1].X < -5 && flight.Points[1].Y < 3);
        Assert.True(flight.Points[2].X < flight.Points[1].X && flight.Points[2].Y > flight.Points[1].Y);
        Assert.Equal(new Vector3(-200, TripPlanner.Hover, 0), flight.Points[^1]);
    }

    [Theory]
    // A crate on the way of the hop, a branch over the climb, and a wall right where the hop ends, which the climb only just clears.
    [InlineData(-6, 0, -0.5f, -5, 1.6f, 0.5f)]
    [InlineData(-16, 5, -1, -15, 6, 1)]
    [InlineData(-10.2f, 0, -8, -9.8f, 2, 8)]
    public void ItRisesOnTheSpotWhereAMountOnTheMoveWouldTouchSomething(float x, float y, float z, float x2, float y2, float z2)
    {
        var maps = new BesideARock();
        maps.Solid.Add(new Box3(new Vector3(x, y, z), new Vector3(x2, y2, z2)));
        Assert.Null(Flown(maps).Ramp);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoOtherStartLeadsIntoAZoneExitUnderTheFlight(bool ground)
    {
        // The exit lies ten yalms on, under the flight as planned.
        var exit = new ZoneExit(1, 7, new TriggerRange(PieceShape.Box, Matrix4x4.CreateScale(1, 4, 2) * Matrix4x4.CreateTranslation(-10, 5, 0)), true) { Listed = true };
        static bool Under(FlightStart s) => s.Leg.Points.Zip(s.Leg.Points.Skip(1)).Any(l => l.First.X >= -10 && l.Second.X < -10
            && float.Lerp(l.First.Y, l.Second.Y, (l.First.X + 10) / (l.First.X - l.Second.X)) < 9);
        IReadOnlyList<FlightStart> Starts(params ZoneExit[] exits)
        {
            var plan = TripPlanner.Plan(new BesideARock { Ground = ground }, Asked, CancellationToken.None, exits: exits).GetAwaiter().GetResult();
            Assert.Null(plan.Failure);
            Assert.Empty(plan.ExitsMet);
            return plan.Legs[0].Starts;
        }
        Assert.Contains(Starts(), Under);
        Assert.DoesNotContain(Starts(exit), Under);
    }

    [Fact]
    public void ItRisesOnTheSpotWhereTheGroundEndsAheadOfTheHop()
        => Assert.Null(Flown(new BesideARock { GroundEnds = -7 }).Ramp);
}
