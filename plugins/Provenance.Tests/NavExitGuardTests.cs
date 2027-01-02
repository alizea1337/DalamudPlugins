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

/// <summary>No way of a trip enters a zone exit, unless the trip goes there: one step inside takes the character into another zone.</summary>
public class NavExitGuardTests
{
    private const uint Here = 5, Beyond = 7;
    private static readonly Vector3 Start = Vector3.Zero, Goal = new(100, 0, 0);

    /// <summary>An exit of 10 by 100 by 10 yalms round a point, turned round the upright axis by <paramref name="turned"/> degrees.</summary>
    private static ZoneExit Exit(Vector3 at, bool listed = true, float turned = 0, Vector3? size = null)
        => new(1, Beyond, new TriggerRange(PieceShape.Box,
            Matrix4x4.CreateScale((size ?? new Vector3(10, 100, 10)) / 2) * Matrix4x4.CreateRotationY(turned * MathF.PI / 180) * Matrix4x4.CreateTranslation(at)), true)
            { Listed = listed };

    /// <summary>Open ground and open air whose one walk and one flight go where they are told.</summary>
    private sealed class Field : ITripMaps
    {
        public Vector3[] Walked = [Start, Goal];
        public Vector3[] Over = [];
        public NavStatus Flight = NavStatus.Ready;
        public bool FlightNow { get; init; }

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, new GroundPath(PathEnd.Complete,
                from == Walked[0] && to == Walked[^1] ? Walked : [from, to], polygons: 2)));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(Flight);
        public Vector3? Lift(Vector3 point, AirMode mode) => point with { Y = MathF.Max(point.Y, 1.5f) };
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => Lift(point, mode);
        public AirPath Fly(Vector3 start, Vector3 to, AirMode mode)
            => new(AirEnd.Complete, AirReason.None, [.. new[] { start }.Concat(Over).Append(to).Select(p => new AirPoint(p, AirMedium.Air))], 130, 4);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, 0f);
        public bool? SmallIsland(Vector3 point) => false;
        /// <summary>Nearer than this (by z) the map knows no free air beside the ways found.</summary>
        public float FreeFrom = float.NegativeInfinity;
        public bool AirTurnClear(Vector3 from, Vector3 to) => MathF.Min(from.Z, to.Z) >= FreeFrom;
        /// <summary>A wall reaches up to here (by z), with open ground beyond it. Null: the ground map tells nothing of walls.</summary>
        public float? WallTo;
        public WallRoom? WallDistance(Vector3 point, float reach) => WallTo is { } wall ? new WallRoom(point, Math.Clamp(point.Z - wall, 0, reach)) : null;
        public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach) => WallTo != null ? new SideRoom(reach, reach) : null;
        public bool GroundTurnClear(Vector3 from, Vector3 to) => WallTo != null;
        /// <summary>The spot drawn to stop at.</summary>
        public Vector3? Spot;
        public Vector3? RandomPointWithin(Vector3 centre, float radius, float rise, ulong seed) => Spot;
    }

    private static TripRequest Asked(bool mayFly = true) => new(Start, Goal, 1f, MayFly: mayFly, MayMount: true, Mounted: true, Flying: false, Diving: false) { ExactLanding = true };

    private static TripPlan Plan(Field maps, TripRequest r, params ZoneExit[] exits)
        => TripPlanner.Plan(maps, r, CancellationToken.None, exits: exits).GetAwaiter().GetResult();

    private static TripLeg Leg(LegKind kind, params Vector3[] points) => new(kind, points);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFlightThroughAnExitGivesWayToTheWalkThatStaysInTheZone(bool flightFirst)
    {
        var maps = new Field { Walked = [Start, new(50, 0, 40), Goal], FlightNow = flightFirst };
        Assert.Equal(LegKind.Fly, Plan(maps, Asked()).Legs[0].Kind);
        var kept = Plan(maps, Asked(), Exit(new(50, 0, 0)));
        Assert.Null(kept.Failure);
        Assert.All(kept.Legs, l => Assert.Equal(LegKind.Walk, l.Kind));
        Assert.Contains(new Vector3(50, 0, 40), kept.Legs[0].Points);
        Assert.Single(kept.ExitsMet);
    }

    [Fact]
    public void AWalkThroughAnExitGivesWayToTheFlightRoundIt()
    {
        var maps = new Field { Over = [new(50, 10, 40)] };
        var kept = Plan(maps, Asked() with { To = Goal }, Exit(new(50, 0, 0)));
        Assert.Null(kept.Failure);
        Assert.Equal(LegKind.Fly, kept.Legs[0].Kind);
        Assert.DoesNotContain(kept.Candidates, c => c.Kind == RouteKind.Ground);
    }

    [Theory]
    [InlineData(true, NavStatus.Ready)]
    [InlineData(false, NavStatus.Ready)]
    [InlineData(true, NavStatus.NoFlightMap)]
    public void WhereEveryWayLeadsThroughAListedExitTheTripStopsWithTheReason(bool mayFly, NavStatus flight)
    {
        var plan = Plan(new Field { Flight = flight }, Asked(mayFly), Exit(new(50, 0, 0)));
        Assert.Contains("leads out of the zone", plan.Failure);
        Assert.True(plan.MapAnswer);
        Assert.False(plan.Retryable);
    }

    [Fact]
    public void AnExitTheTableDoesntHaveNeverCostsATrip()
    {
        var before = Plan(new Field(), Asked());
        var kept = Plan(new Field(), Asked(), Exit(new(50, 0, 0), listed: false));
        Assert.Null(kept.Failure);
        Assert.Equal(before.Legs[0].Points, kept.Legs[0].Points);
        Assert.Single(kept.ExitsMet);
        // Where another way is there, that one is taken all the same.
        Assert.Equal(LegKind.Walk, Plan(new Field { Walked = [Start, new(50, 0, 40), Goal] }, Asked(), Exit(new(50, 0, 0), listed: false)).Legs[0].Kind);
    }

    [Theory]
    // Right in it; beside the middle the table names, which may hang over the ground; and just outside of it, not entered at all.
    [InlineData(100, 0, 0)]
    [InlineData(102, 60, 0)]
    [InlineData(106.5f, 0, 0)]
    public void AnExitTheTripGoesToIsNone(float x, float y, float z)
    {
        var plan = Plan(new Field(), Asked(), Exit(new(x, y, z)));
        Assert.Null(plan.Failure);
        Assert.Empty(plan.ExitsMet);
    }

    [Fact]
    public void AWalkAcrossABorderMayGoOnThreeYalmsPastItsMiddle()
        => Assert.Empty(Plan(new Field(), Asked(), Exit(new(96.9f, 0, 0), size: new(2, 100, 10))).ExitsMet);

    /// <summary>Two flights the game really took out of the zone, there and back, each a second or two after it came to the exit: what is met here was one. Positions count from the start.</summary>
    [Fact]
    public void AFlightThatOnceBouncedBetweenTwoZonesMeetsTheExitOfEach()
    {
        var there = new ExitGuard([Exit(new(12.9f, 7.7f, 27.7f), turned: 32, size: new(34.3f, 29.9f, 24.8f))], Asked() with { From = default, To = new(-1690, -74.5f, 496.4f) });
        Assert.NotNull(there.Entered([Leg(LegKind.Fly, default, new(25, 1.1f, 72.4f), new(28, 1.5f, 81.7f))]));
        var back = new ExitGuard([Exit(new(-26.8f, 32.3f, -20.5f), turned: 54, size: new(36.9f, 108.4f, 26.7f))], Asked() with { From = default, To = new(-521.5f, -71.8f, 1461.4f) });
        Assert.NotNull(back.Entered([Leg(LegKind.Fly, default, new(-38.8f, 0.8f, -13.3f), new(-46.7f, 2.9f, -13.3f))]));
    }

    [Fact]
    public void ATurnedExitIsMetWhereItReallyLies()
    {
        // 40 yalms long and 2 deep, its middle 15 beside the way: along it, it stays clear; turned across, it reaches over.
        var size = new Vector3(40, 100, 2);
        Assert.Empty(Plan(new Field(), Asked(false), Exit(new(50, 0, 15), size: size)).ExitsMet);
        Assert.Single(Plan(new Field(), Asked(false), Exit(new(50, 0, 15), turned: 60, size: size)).ExitsMet);
    }

    [Fact]
    public void OneTheCharacterStandsInCountsOnceItHasLeftIt()
    {
        var guard = new ExitGuard([Exit(Start)], Asked());
        Assert.Null(guard.Entered([Leg(LegKind.Walk, Start, new(3, 0, 0), new(30, 0, 0), Goal)]));
        Assert.NotNull(guard.Entered([Leg(LegKind.Walk, Start, new(30, 0, 0), new(2, 0, 2), Goal)]));
    }

    [Fact]
    public void AJumpIsFollowedOverItsHeightAndADropOutFromTheEdge()
    {
        var (from, to) = (new Vector3(40, 4, 0), new Vector3(44, 0, 0));
        ExitGuard Over(Vector3 at) => new([Exit(at, size: new Vector3(1, 1, 1))], Asked());
        TripLeg Crossing(LinkKind kind) => new(LegKind.Crossing, [from, to], Crossing: new GroundLink(from, to, kind, false, 1));
        Assert.NotNull(Over(new(42, 5.9f, 0)).Entered([Crossing(LinkKind.Jump)]));
        Assert.NotNull(Over(new(43.5f, 3.8f, 0)).Entered([Crossing(LinkKind.Drop)]));
        Assert.Null(Over(new(43.5f, 3.8f, 0)).Entered([Leg(LegKind.Walk, from, to)]));
        // What a lift carries the character through it doesn't walk through.
        Assert.Null(Over(new(42, 2, 0)).Entered([Leg(LegKind.Link, from, to)]));
    }

    private static TripPlan Shaped(Field maps, bool mayFly, params ZoneExit[] exits)
        => TripPlanner.Plan(maps, Asked(mayFly), CancellationToken.None, variation: new TripVariation(1), exits: exits).GetAwaiter().GetResult();

    /// <summary>A walk, alone or beside a lift that gets there two seconds sooner: then both ways are finished before one is taken, which is the walk, as it has no stop.</summary>
    private static TripPlan Walked(Field maps, TripRequest r, bool lift, params ZoneExit[] exits)
    {
        var walked = maps.Walked.Zip(maps.Walked.Skip(1), Vector3.Distance).Sum();
        var times = new TripTimeModel { SprintSeconds = 0, LinkSeconds = new Dictionary<LinkKind, float> { [LinkKind.Lift] = (walked - 10) / TripTimeModel.StartingRunSpeed - 2 } };
        NavLink[] links = lift
            ? [new(3, Here, LinkTableKind.Lift, new LinkHolder(LinkTrigger.Npc, 1003597), new(5, 0, 0), new(95, 0, 0), 3, 0, 0, 0, [], false, 0, false, 0, "")]
            : [];
        var plan = TripPlanner.Plan(maps, r, CancellationToken.None, links, new TripVariation(1), times, exits).GetAwaiter().GetResult();
        Assert.Null(plan.Failure);
        Assert.Empty(plan.ExitsMet);
        Assert.Equal(RouteKind.Ground, plan.Kind);
        Assert.Equal(lift ? 2 : 0, plan.Candidates.Count(c => c.Shape != null));
        return plan;
    }

    private static readonly TripRequest OnFoot = Asked(mayFly: false) with { MayMount = false, Mounted = false };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWalkOnlyItsShapingTakesIntoAnExitStaysAsItWasFound(bool lift)
    {
        // The corner hugs a wall and is moved off it. The exit begins (half a yalm before its box) halfway to where it is moved.
        Vector3 corner = new(50, 0, 40);
        var maps = new Field { Walked = [Start, corner, Goal], WallTo = corner.Z };
        var moved = Walked(maps, OnFoot, lift).Legs[0].Points.Max(p => p.Z);
        Assert.InRange(moved, corner.Z + 0.2f, corner.Z + 2);
        var kept = Walked(maps, OnFoot, lift, Exit(new(50, 0, (corner.Z + moved) / 2 + 0.5f + 5)));
        Assert.Equal([Start, corner, Goal], kept.Legs[0].Points);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWayWhoseSpotToStopAtLiesInAnExitEndsAsAsked(bool lift)
    {
        // Beside the goal, in an exit that neither the way nor the goal comes near.
        var spot = Goal + new Vector3(-2, 0, 2);
        var maps = new Field { Spot = spot };
        var r = OnFoot with { VariedEnd = true, EndRange = 4 };
        Assert.Equal(spot, Walked(maps, r, lift).EndSpot);
        var kept = Walked(maps, r, lift, Exit(spot + new Vector3(0, 0, 4.6f)));
        Assert.Null(kept.EndSpot);
        Assert.Equal([Start, Goal], kept.Legs[0].Points);
    }

    [Fact]
    public void AFlightOnlyItsShapingTakesIntoAnExitStaysAsItWasFound()
    {
        // A right angle, flown as a wide arc well inside the corner. The exit stands in the middle of the arc.
        Vector3 corner = new(0, 10, 60);
        var maps = new Field { Over = [new(0, 10, 20), corner, new(150, 10, 60)], FreeFrom = 30 };
        var shaped = Shaped(maps, mayFly: true).Legs[0];
        Assert.Equal(LegKind.Fly, shaped.Kind);
        var arc = shaped.Points.MinBy(p => MathF.Abs(p.X - (corner.Z - p.Z)) + MathF.Abs(p.Y - corner.Y));
        Assert.InRange(Vector3.Distance(arc, corner), 3, 12);
        var kept = Shaped(maps, true, Exit(arc, size: new Vector3(0.2f)));
        Assert.Null(kept.Failure);
        Assert.Equal(LegKind.Fly, kept.Legs[0].Kind);
        Assert.Contains(corner, kept.Legs[0].Points);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAetheryteWhoseOnlyWayLeadsThroughAListedExitHasNoWayToTheGoal(bool listed)
    {
        // From the start straight through the exit; from beyond it the way is clear.
        Vector3 beyond = new(70, 0, 0);
        var times = await MapTravelTimes.Estimate(new Field(), p => p, [Start, beyond], Goal, 1f, mayFly: false, new TripTimeModel(), CancellationToken.None,
            exits: [Exit(new(50, 0, 0), listed)]);
        Assert.Equal(listed, float.IsPositiveInfinity(times[0]!.Value));
        Assert.True(float.IsFinite(times[1]!.Value));
    }

    [Fact]
    public void OnlyAnExitWhereTheTableHasItIsTakenAtItsWord()
    {
        var read = Exit(new(50, 0, 0), listed: false);
        ZoneBorders Table(Vector3 at, Vector3 arrival) => new([new(Here, Beyond, at, default), new(Beyond, Here, default, arrival)]);
        ZoneExit Compared(ZoneBorders table) => ZoneExit.Compared([read], Here, table).Single();
        Assert.True(Compared(Table(new(50.5f, 0, 0), new(60, 0, 0))).Listed);
        Assert.False(Compared(Table(new(60, 0, 0), new(80, 0, 0))).Listed);
        // Whoever comes in here would be taken straight out again: the box is read too large.
        Assert.False(Compared(Table(new(50, 0, 0), new(54, 0, 0))).Listed);
        Assert.Empty(ZoneExit.Compared([read with { To = Here }], Here, ZoneBorders.Empty));
    }
}
