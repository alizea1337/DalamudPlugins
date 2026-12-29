using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>What of the ground a plan asks for, and waits for, while the zone's map is still being built round the character.</summary>
public class NavPlanWaitTests
{
    private static readonly Vector3 Goal = new(200, 0, 0);

    /// <summary>Open ground and air, a roof over the goal, and a ground map that is built from <see cref="BuiltFrom"/> on.</summary>
    private sealed class Zone : ITripMaps
    {
        public float RoofReach = 4, BuiltFrom = float.NegativeInfinity;
        public int FarWalks, Flights;
        public bool FlightNow { get; init; }
        public bool AirJoins = true;

        private bool Roof(Vector3 p) => Vector2.Distance(new(p.X, p.Z), new(Goal.X, Goal.Z)) < RoofReach;
        private float GroundAt(Vector3 p) => Roof(p) ? 6 : 0;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
        {
            if (MathF.Min(from.X, to.X) < Goal.X - 60) FarWalks++;
            if (MathF.Min(from.X, to.X) < BuiltFrom) return Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.NotReady, null));
            // Nothing walks on or off the roof.
            var joined = MathF.Abs(from.Y - to.Y) < 1;
            return Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready,
                new GroundPath(joined ? PathEnd.Complete : PathEnd.Unreachable, joined ? [from, to] : [from], polygons: 2)));
        }
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);
        public Vector3? Lift(Vector3 point, AirMode mode) => point with { Y = MathF.Max(point.Y, GroundAt(point) + 1.5f) };
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => Lift(point, mode);
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode)
        {
            Flights++;
            if (!AirJoins) return AirPath.None(AirReason.DifferentRegions);
            return new(AirEnd.Complete, AirReason.None, [new(from, AirMedium.Air), new(to, AirMedium.Air)], Vector3.Distance(from, to), 2);
        }
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, GroundAt(point));
        public bool? SmallIsland(Vector3 point) => false;
        public bool AirTurnClear(Vector3 from, Vector3 to) => true;
        public Vector3? JoinedGroundNear(Vector3 point, float across, float rise, Vector3 from) => point.X >= BuiltFrom ? point with { Y = 0 } : null;
    }

    private static TripPlan Plan(Zone maps, bool flying = false, Vector3? goal = null)
        => TripPlanner.Plan(maps, new TripRequest(flying ? new(0, 50, 0) : default, goal ?? Goal, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: flying, Diving: false)
            { ExactLanding = true }, CancellationToken.None).GetAwaiter().GetResult();

    [Fact]
    public void ALandingNearTheGoalNeedsNoGroundBetweenItAndTheCharacter()
    {
        var maps = new Zone { BuiltFrom = 150 };
        var plan = Plan(maps, flying: true);
        Assert.Null(plan.Failure);
        Assert.InRange(plan.Legs[0].Points[^1].X, 190, 196);
        Assert.Equal(0, maps.FarWalks);
    }

    [Fact]
    public void WhereNothingNearTheGoalCanBeLandedOnTheWholeWayToTheCharacterIsLookedAt()
    {
        var plan = Plan(new Zone { RoofReach = 45 }, flying: true);
        Assert.Null(plan.Failure);
        Assert.InRange(plan.Legs[0].Points[^1].X, 140, 155);
        // While that ground isn't built it isn't known, not ruled out.
        var pending = Plan(new Zone { RoofReach = 45, BuiltFrom = 150 }, flying: true);
        Assert.True(pending.Retryable);
        Assert.False(pending.MapAnswer);
    }

    [Fact]
    public void AFlightThatIsThereAtOnceWaitsForNoGroundOnTheWay()
    {
        var maps = new Zone { FlightNow = true, BuiltFrom = 150 };
        var plan = Plan(maps);
        Assert.Null(plan.Failure);
        Assert.Equal(LegKind.Fly, plan.Legs[0].Kind);
        Assert.Equal(0, maps.FarWalks);
        // The flight map still being made: the ground is asked first, as ever.
        Assert.True(Plan(new Zone { BuiltFrom = 150 }).Retryable);
    }

    [Fact]
    public void WhereNoFlightGetsThereTheGroundIsAskedAndTheFlightNotAgain()
    {
        var plan = Plan(new Zone { AirJoins = false });
        var maps = new Zone { FlightNow = true, AirJoins = false };
        var early = Plan(maps);
        Assert.Equal(LegKind.Walk, plan.Legs[0].Kind);
        Assert.Equal(plan.Legs[0].Points, early.Legs[0].Points);
        Assert.Equal(plan.Note, early.Note);
        Assert.Equal(1, maps.Flights);
    }

    [Theory]
    [InlineData(38, LegKind.Walk, 1)]
    // Hardly further than a way is flown from: the walk says how long it is.
    [InlineData(41, LegKind.Fly, 1)]
    [InlineData(60, LegKind.Fly, 0)]
    public async Task OnlyATripFarEnoughForAnyWalkIsFlownUnasked(float away, LegKind kind, int walks)
    {
        var maps = new Zone { FlightNow = true, RoofReach = 0 };
        var plan = await TripPlanner.Plan(maps, new TripRequest(Goal + new Vector3(-away, 0, 0), Goal, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: false, Diving: false)
            { ExactLanding = true }, CancellationToken.None);
        Assert.Equal(kind, plan.Legs[0].Kind);
        Assert.Equal(walks, plan.Candidates.Count(c => c.Kind == RouteKind.Ground));
    }
}
