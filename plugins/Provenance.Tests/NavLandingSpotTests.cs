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

/// <summary>
/// Where a flight comes down: under its own end, straight ahead, the same spot whatever the trip's seed; the nearest good spot by the goal
/// where that one won't do (a roof, something hanging low over it, a refusal) or is better left (another player there, or the trip got
/// stuck after landing there); never no landing for lack of a better one; and the simulated mount comes down on it.
/// </summary>
public class NavLandingSpotTests
{
    /// <summary>
    /// Open ground at height 0 with free air from a yalm up; a roof (ground 3 up, not joined to the rest) where told. Walks and
    /// flights are straight. Every search is counted.
    /// </summary>
    private sealed class Field : ITripMaps
    {
        public Func<Vector3, bool> Roof = _ => false;
        public Func<Vector3, bool> FlightReaches = _ => true;
        public bool NorthDoor;
        /// <summary>The underside of what hangs over a point (null: open sky), as the flight map keeps its margin below it.</summary>
        public Func<Vector3, float?> Overhead = _ => null;
        /// <summary>Floor the game marks "no landing".</summary>
        public Func<Vector3, bool> Marked = _ => false;
        public int Walks, Flights;

        public bool NoLanding(Vector3 point) => Marked(point);

        private float GroundAt(Vector3 p) => Roof(p) ? 3f : 0f;

        /// <summary>The flight map's room above a line: up to its margin (1.5) below what hangs over it; open sky can't tell.</summary>
        public float? FreeHeight(Vector3 from, Vector3 to)
            => MathF.Min(Overhead(from) ?? float.PositiveInfinity, Overhead(to) ?? float.PositiveInfinity) is var under && float.IsFinite(under)
                ? MathF.Max(0, under - 1.5f - MathF.Max(from.Y, to.Y)) : null;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
        {
            Walks++;
            // A roof is an island of its own: nothing walks on or off it.
            var joined = Roof(from) == Roof(to);
            Vector3[] way = [from, to];
            // The only way through a 24-yalm building is the door opposite the approach.
            if (NorthDoor && joined && (from == Goal || to == Goal))
            {
                var outside = from == Goal ? to : from;
                if (outside.Z < 12f)
                {
                    way = [Goal, new(0, 0, 16), new(16, 0, 16), new(16, 0, outside.Z), outside];
                    if (to == Goal) Array.Reverse(way);
                }
            }
            return Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready,
                new GroundPath(joined ? PathEnd.Complete : PathEnd.Unreachable, joined ? way : [from], polygons: 2)));
        }

        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);
        public Vector3? Lift(Vector3 point, AirMode mode) => point with { Y = MathF.Max(point.Y, GroundAt(point) + 1) };
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => point with { Y = MathF.Max(point.Y, GroundAt(point) + 1) };

        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode)
        {
            Flights++;
            return FlightReaches(to)
                ? new AirPath(AirEnd.Complete, AirReason.None, [new AirPoint(from, AirMedium.Air), new AirPoint(to, AirMedium.Air)], Vector3.Distance(from, to), 2)
                : new AirPath(AirEnd.NoRoute, AirReason.DifferentRegions, [], 0, 1);
        }

        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, GroundAt(point));
        public bool? SmallIsland(Vector3 point) => Roof(point);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => Roof(from) == Roof(to);
        public bool AirTurnClear(Vector3 from, Vector3 to) => FlightReaches(to);
    }

    private static readonly Vector3 Goal = new(0, 0, 0);

    /// <summary>From the ground 150 yalms off, mounting and flying to an NPC (range 1): the flight ends over the goal.</summary>
    private static TripRequest FromAfar() => new(new Vector3(0, 0, -150), Goal, 1f, MayFly: true, MayMount: true, Mounted: false, Flying: false, Diving: false);

    private static TripPlan Plan(ITripMaps maps, TripRequest r, TripVariation variation)
        => TripPlanner.Plan(maps, r, CancellationToken.None, variation: variation).GetAwaiter().GetResult();

    /// <summary>Where the plan's flight comes down, and how far the walk on from there is.</summary>
    private static (Vector3 Landing, float Walk) Landed(TripPlan plan)
    {
        Assert.Null(plan.Failure);
        var flight = plan.Legs[0];
        Assert.Equal(LegKind.Fly, flight.Kind);
        Assert.True(flight.Land);
        var landing = flight.Points[^1] - new Vector3(0, TripPlanner.Hover, 0);
        var walk = plan.Legs.Skip(1).Sum(l => l.Length);
        return (landing, walk);
    }

    [Theory]
    [InlineData(12f)]
    [InlineData(3f)]
    public void AFlightToACoveredGoalEndsOutsideAndWalksToTheOriginalGoal(float roofRadius)
    {
        var maps = new Field { Roof = p => p.Y > 0.5f && MathF.Abs(p.X) < roofRadius && MathF.Abs(p.Z) < roofRadius };
        var plan = Plan(maps, FromAfar(), new TripVariation(1, Exact: true));

        var (landing, walk) = Landed(plan);
        Assert.Equal(0f, landing.Y);
        Assert.True(landing.Z <= -roofRadius, $"landed at {landing}");
        Assert.True(walk >= roofRadius);
        Assert.Equal(Goal, plan.Legs[^1].Points[^1]);
    }

    [Fact]
    public void AFlightFromBehindTheBuildingLandsAtTheDoorOnTheOtherSide()
    {
        var maps = new Field
        {
            NorthDoor = true,
            Roof = p => p.Y > 0.5f && MathF.Abs(p.X) < 12 && MathF.Abs(p.Z) < 12,
        };

        var plan = Plan(maps, FromAfar(), new TripVariation(1, Exact: true));

        var (landing, walk) = Landed(plan);
        Assert.Equal(new Vector3(0.5f, 0, 16f), landing);
        Assert.Equal(Vector3.Distance(Goal, landing), walk, 2);
        Assert.Equal(Goal, plan.Legs[^1].Points[^1]);
    }

    [Fact]
    public void AShortApproachCanLandBesideTheGoalWithoutAnExtraWalk()
    {
        var maps = new Field { Roof = p => p.Y > 0.5f && MathF.Abs(p.X) < 0.8f && MathF.Abs(p.Z) < 0.8f };
        var plan = Plan(maps, FromAfar(), new TripVariation(1, Exact: true));

        var (landing, walk) = Landed(plan);
        Assert.Equal(new Vector3(0, 0, -1.5f), landing);
        Assert.Equal(0f, walk);
        Assert.True(TripPlanner.GetsThere(landing, Goal, FromAfar().Range));
    }

    [Fact]
    public void AFlightLandsUnderItsOwnEndWhateverTheTripsSeedAndLooksNoFurther()
    {
        var maps = new Field();
        for (var seed = 1; seed <= 20; seed++)
        {
            maps.Walks = maps.Flights = 0;
            var (landing, walk) = Landed(Plan(maps, FromAfar(), new TripVariation(seed)));
            Assert.Equal(Goal, landing);
            Assert.Equal(0f, walk);
            // The walk there and the walk on from under the flight's end; the one flight.
            Assert.Equal(2, maps.Walks);
            Assert.Equal(1, maps.Flights);
        }
    }

    [Fact]
    public void ALandingWithAnotherPlayerOnItIsLeftForTheNearestFreeOne()
    {
        var maps = new Field();
        // Someone stands on the spot under the flight's end (the goal).
        var r = FromAfar() with { Occupied = [Goal] };
        var (landing, walk) = Landed(Plan(maps, r, new TripVariation(1)));
        Assert.Equal(new Vector3(0, 0, -1.5f), landing);
        Assert.True(walk <= 1.5f);
        // The flight found is led to it: no other flight is searched for.
        Assert.Equal(1, maps.Flights);
    }

    [Fact]
    public void AFlightIsNeverLedFarForTheSakeOfAFreeSpot()
    {
        // A crowd fills everything within 9 yalms of the goal: nobody walks that far for a free landing.
        var maps = new Field();
        var crowd = new List<Vector3>();
        for (var x = -9; x <= 9; x++)
            for (var z = -9; z <= 9; z++) crowd.Add(new Vector3(x, 0, z));
        Assert.Equal(Goal, Landed(Plan(maps, FromAfar() with { Occupied = crowd }, new TripVariation(1))).Landing);
    }

    [Fact]
    public void SavedRefusalsOnEveryLandingNeverFailTheTrip()
    {
        var maps = new Field();
        var known = new List<Vector3>();
        for (var x = -20; x <= 20; x += 2)
            for (var z = -20; z <= 20; z += 2) known.Add(new Vector3(x, 0, z));
        for (var seed = 1; seed <= 20; seed++)
            Assert.Null(Plan(maps, FromAfar(), new TripVariation(seed) { RefusedKnown = known }).Failure);
    }

    [Theory]
    [InlineData(1.9f, 3f)] // other floor is near: the first spot off the marked floor
    [InlineData(2.4f, 4.5f)] // and not one beside it, as the mount may come down a yalm off its spot
    [InlineData(30f, 0f)] // none near: under the flight's own end, as on any floor
    public void FloorMarkedNoLandingIsLandedOnOnlyWhereNoOtherFloorIsNear(float marked, float off)
    {
        var maps = new Field { Marked = p => new Vector2(p.X, p.Z).Length() < marked };
        for (var seed = 1; seed <= 3; seed++)
            Assert.Equal(new Vector3(0, 0, -off), Landed(Plan(maps, FromAfar(), new TripVariation(seed))).Landing);
    }

    [Fact]
    public void ASpotBesideMarkedFloorIsStillBetterThanTheMarkedFloor()
    {
        // Only a ring of plain floor round the goal, too narrow to come down in the middle of.
        var maps = new Field { Marked = p => new Vector2(p.X, p.Z).Length() is < 2.4f or > 3.6f };
        Assert.Equal(new Vector3(0, 0, -3), Landed(Plan(maps, FromAfar(), new TripVariation(1))).Landing);
    }

    [Fact]
    public void TheGroundMapKnowsFloorMarkedNoLandingAlsoWhenItComesFromItsSavedTiles()
    {
        // A low step of marked floor beside plain floor.
        var scene = new ZoneScene.Builder().Floor(0, 0, 16, 16, 0).Block(new Vector3(8.6f, 0, 0), new Vector3(16, 0.4f, 16), Surfaces.LandingBarred).Build();
        var settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };
        using var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(GroundTile.FromBytes(builder.Build(scene, tile).ToBytes(settings), settings));
        Assert.True(ground.NoLanding(new Vector3(12, 0.4f, 8)));
        Assert.False(ground.NoLanding(new Vector3(4, 0, 8)));
        // Off the map nothing is marked.
        Assert.False(ground.NoLanding(new Vector3(200, 0, 200)));
    }

    [Fact]
    public void ACrowdedFlightEndIsKeptWhenNoOtherLandingWorks()
    {
        // Someone stands on the spot under the flight's end; every other spot is open on paper but no flight reaches it.
        var maps = new Field { FlightReaches = p => MathF.Abs(p.X) < 0.1f && MathF.Abs(p.Z) < 0.1f };
        Assert.Equal(Goal, Landed(Plan(maps, FromAfar() with { Occupied = [Goal] }, new TripVariation(1))).Landing);
    }

    [Fact]
    public void ALandingIsCrowdedByAPlayerNearItOnItsOwnLevel()
    {
        Vector3[] others = [new(10, 0, 10)];
        Assert.True(LandingChoice.Crowded(new Vector3(10.5f, 0, 10), others));
        Assert.False(LandingChoice.Crowded(new Vector3(12f, 0, 10), others));
        Assert.False(LandingChoice.Crowded(new Vector3(10.5f, 8f, 10), others));
    }

    [Fact]
    public void ExactModeAnExactEndAndASavedLandingLandOnTheirSpotWhoeverStandsThere()
    {
        var maps = new Field();
        var crowded = FromAfar() with { Occupied = [Goal] };
        foreach (var (r, variation) in new[]
        {
            (crowded, new TripVariation(4, Exact: true)),
            (crowded with { ExactLanding = true }, new TripVariation(4)),
            (crowded with { PreciseEnd = true, Range = 0.3f }, new TripVariation(4)),
        })
            Assert.Equal(Goal, Landed(Plan(maps, r, variation)).Landing);
    }

    /// <summary>
    /// Heritage Found's Electrope Strike aetheryte, as a report found it: the crystal's collider (one no mount lands on) hangs 3.7 yalms
    /// over the base round it, so a mount that comes down beside the crystal can neither be set down nor climb straight out. Here
    /// something hangs 3.7 up over everything within 3 yalms of the goal.
    /// </summary>
    private static Field UnderACrystal() => new() { Overhead = p => p.X * p.X + p.Z * p.Z < 9f ? 3.7f : null };

    [Fact]
    public void AMountIsNeverBroughtDownUnderSomethingHangingLowOverTheGroundEvenAtTheGoal()
    {
        var maps = UnderACrystal();
        // A spot to craft at the aetheryte (within 7) and an NPC under the overhang itself (within 1): every way of choosing a landing.
        foreach (var range in new[] { 7f, 1f })
            foreach (var variation in new[] { new TripVariation(1), new TripVariation(1, Exact: true), new TripVariation(1) { TakeBest = true } })
                for (var seed = 1; seed <= 20; seed++)
                {
                    var r = FromAfar() with { Range = range };
                    var plan = Plan(maps, r, variation with { Seed = seed });
                    var (landing, _) = Landed(plan);
                    Assert.True(new Vector2(landing.X, landing.Z).Length() >= 3f, $"range {range}, {variation with { Seed = seed }}: lands under the overhang at {landing}");
                    Assert.True(TripPlanner.GetsThere(plan.Legs[^1].Points[^1], Goal, r.Range), $"range {range}, seed {seed}: ends at {plan.Legs[^1].Points[^1]}");
                }
    }

    [Fact]
    public void WhereEveryLandingNearIsTightTheMountStillComesDownNearTheGoalAsBefore()
    {
        // Branches 3.7 up over the whole field: no roomy landing anywhere, so the tight ones are taken (the map can't tell a branch
        // from a crystal's collider; a real refusal is handled by the trip).
        var maps = new Field { Overhead = _ => 3.7f };
        foreach (var variation in new[] { new TripVariation(1), new TripVariation(1, Exact: true), new TripVariation(1) { TakeBest = true } })
            for (var seed = 1; seed <= 10; seed++)
            {
                var plan = Plan(maps, FromAfar(), variation with { Seed = seed });
                var (landing, walk) = Landed(plan);
                Assert.True(walk < 0.01f, $"seed {seed}: lands at {landing}, walks {walk:0.00}");
                Assert.True(TripPlanner.GetsThere(plan.Legs[^1].Points[^1], Goal, 1f), $"seed {seed}: ends at {plan.Legs[^1].Points[^1]}");
            }
    }

    [Fact]
    public void WhereTheGroundUnderTheFlightsEndWasRefusedAndNoOtherLandingIsReachedTheFlightEndsInTheAirWithinRange()
    {
        // Only the air over the goal is reached; the ground under it refused the mount.
        var maps = new Field { FlightReaches = p => new Vector2(p.X, p.Z).Length() < 0.5f };
        var plan = Plan(maps, FromAfar() with { Range = 7f }, new TripVariation(3) { RefusedLanding = Goal });
        Assert.Null(plan.Failure);
        Assert.Single(plan.Legs);
        Assert.Equal(LegKind.Fly, plan.Legs[0].Kind);
        Assert.False(plan.Legs[0].Land);
        Assert.True(Vector3.Distance(plan.Legs[0].Points[^1], Goal) <= 7f, $"ends at {plan.Legs[0].Points[^1]}");
    }

    [Fact]
    public void InTheAirWithNoWayThroughItTheMountIsNotBroughtStraightDownOnARefusedLanding()
    {
        // No flight anywhere: the last resort comes down straight below, unless the game refused that spot this trip.
        var maps = new Field { FlightReaches = _ => false };
        var r = new TripRequest(new Vector3(0, 10, 0), new Vector3(0, 0, 60), 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var down = Plan(maps, r, new TripVariation(3));
        Assert.Null(down.Failure);
        Assert.Equal(new Vector3(0, 0, 0), down.Legs[0].Points[^1] - new Vector3(0, TripPlanner.Hover, 0));

        var refused = Plan(maps, r, new TripVariation(3) { RefusedLanding = new Vector3(0, 0, 0) });
        Assert.NotNull(refused.Failure);
        Assert.DoesNotContain(refused.Legs, l => l.Land);
    }

    [Fact]
    public void AfterTheGameRefusedALandingNoPlanOfTheTripComesDownNearItAndTheReplayCarriesIt()
    {
        var maps = new Field();
        var refused = new Vector3(0, 0, 0);
        // Refused on this trip, or on an earlier trip to the same place: kept away from alike.
        foreach (var variation in new[] { new TripVariation(1), new TripVariation(1, Exact: true), new TripVariation(1) { TakeBest = true } })
            foreach (var carried in new[] { false, true })
                for (var seed = 1; seed <= 20; seed++)
                {
                    var v = carried ? variation with { Seed = seed, RefusedBefore = refused } : variation with { Seed = seed, RefusedLanding = refused };
                    var plan = Plan(maps, FromAfar(), v);
                    var (landing, _) = Landed(plan);
                    Assert.True(Vector3.Distance(landing, refused) >= LandingChoice.AwayFromRefused, $"{v}: lands at {landing}");
                    Assert.True(TripPlanner.GetsThere(plan.Legs[^1].Points[^1], Goal, 1f), $"{v}: ends at {plan.Legs[^1].Points[^1]}");
                }

        var logged = new TripVariation(5) { RefusedLanding = new Vector3(-216.5f, 31.39f, 123.34f), RefusedBefore = new Vector3(-217f, 31.4f, 124f) };
        var line = TripReplay.Arguments(1191, FromAfar(), logged, null);
        Assert.Contains("--refused-landing -216.5/31.39/123.34", line);
        Assert.Contains("--refused-before -217/31.4/124", line);
        Assert.Equal(logged, TripReplay.Read(line.Split(' ')).Variation);
    }

    [Fact]
    public void AfterGettingStuckWhereItLandedALaterFlightComesDownBesideIt()
    {
        var maps = new Field();
        var r = FromAfar();
        var trip = new Trip(r, 1, openAhead: null);
        var plan = Plan(maps, r, trip.Variation);
        var (landing, _) = Landed(plan);
        // Landed, then stuck on the walk on: a step aside, then the way from there is asked for.
        var walk = new TripLeg(LegKind.Walk, [landing, Goal + new Vector3(0, 0, 30)]);
        trip.Planned(plan with { Legs = [.. plan.Legs.SkipWhile(l => l.Kind != LegKind.Fly)], MountFirst = false }, 0); // on the flight: the trip has been on it
        trip.Planned(plan with { Legs = [walk, new TripLeg(LegKind.Walk, [Goal + new Vector3(0, 0, 30), Goal])] }, 0);
        // Something the map doesn't know of holds the character where it came down.
        for (var t = 0.0; t < 30 && trip.Phase != TripPhase.Replanning && !trip.Over; t += 1 / 30.0)
            trip.Tick(new TripSense(t, landing, 0, Mounted: false, Flying: false, Diving: false, Busy: false));
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(landing, trip.Variation.BlockedLanding);
        // The next plan, and a later one from the air (a map change, a new goal close by), come down beside it.
        var again = r with { From = new Vector3(0, 30, -70), Mounted = true, Flying = true };
        foreach (var best in new[] { true, false })
        {
            var (next, _) = Landed(Plan(maps, again, trip.Variation with { TakeBest = best }));
            Assert.InRange(Vector3.Distance(next, landing), LandingChoice.AwayFromBlocked, LandingChoice.AwayFromBlocked + 2f);
        }
        var kept = new TripVariation(5) { BlockedLanding = new Vector3(1.5f, 0, -2.25f) };
        var logged = TripReplay.Arguments(132, r, kept, null);
        Assert.Contains("--blocked-landing 1.5/0/-2.25", logged);
        Assert.Equal(kept, TripReplay.Read(logged.Split(' ')).Variation);
    }

    /// <summary>
    /// A trip that has flown once and is re-planned with a new landing for a second flight: getting stuck on foot before that take-off
    /// says nothing against the new landing.
    /// </summary>
    [Fact]
    public void ANewLandingForALaterFlightIsNotBlockedByBeingStuckBeforeItsTakeOff()
    {
        var maps = new Field();
        var r = FromAfar();
        var trip = new Trip(r, 3, openAhead: null);
        var plan = Plan(maps, r, trip.Variation);
        trip.Planned(plan with { MountFirst = false }, 0); // on the first flight
        var (landing, _) = Landed(plan);
        var second = landing + new Vector3(4, 0, 4);
        var walk = new TripLeg(LegKind.Walk, [r.From, r.From + new Vector3(0, 0, 30)]);
        var secondFlight = plan.Legs[0] with { Points = [.. plan.Legs[0].Points.Take(plan.Legs[0].Points.Count - 1), second + new Vector3(0, TripPlanner.Hover, 0)] };
        trip.Planned(plan with { Legs = [walk, secondFlight], MountFirst = false }, 0);
        for (var t = 0.0; t < 30 && trip.Phase != TripPhase.Replanning && !trip.Over; t += 1 / 30.0)
            trip.Tick(new TripSense(t, r.From, 0, Mounted: false, Flying: false, Diving: false, Busy: false));
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Null(trip.Variation.BlockedLanding);
    }

    /// <summary>
    /// Stuck on foot before the take-off, then a re-plan that walks instead: getting stuck again on that walk still says nothing about a
    /// landing the trip never flew to.
    /// </summary>
    [Fact]
    public void AWalkReplannedAfterBeingStuckBeforeTheTakeOffNeverBlocksTheLanding()
    {
        var maps = new Field();
        var r = FromAfar();
        var trip = new Trip(r, 3, openAhead: null);
        var plan = Plan(maps, r, trip.Variation);
        var (landing, _) = Landed(plan);
        var walk = new TripLeg(LegKind.Walk, [r.From, r.From + new Vector3(0, 0, 30)]);
        trip.Planned(plan with { Legs = [walk, .. plan.Legs], MountFirst = false }, 0);
        // Before reaching the take-off, a re-plan (after a step aside, a map change) walks the whole way: no flight leg at all.
        trip.Planned(plan with { Legs = [new TripLeg(LegKind.Walk, [r.From, r.From + new Vector3(0, 0, 60)])], MountFirst = false }, 0);
        for (var t = 0.0; t < 30 && trip.Phase != TripPhase.Replanning && !trip.Over; t += 1 / 30.0)
            trip.Tick(new TripSense(t, r.From, 0, Mounted: false, Flying: false, Diving: false, Busy: false));
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Null(trip.Variation.BlockedLanding);
    }

    /// <summary>
    /// Stuck on foot on the way to the take-off: nothing there says a word against the landing of the flight still ahead, so no later plan
    /// is kept away from it.
    /// </summary>
    [Fact]
    public void StuckOnFootBeforeTheTakeOffKeepsTheLanding()
    {
        var maps = new Field();
        var r = FromAfar();
        var trip = new Trip(r, 3, openAhead: null);
        var plan = Plan(maps, r, trip.Variation);
        Assert.Contains(plan.Legs, l => l.Kind == LegKind.Fly);
        // A walk first (to where the flight starts), then the flight.
        var walk = new TripLeg(LegKind.Walk, [r.From, r.From + new Vector3(0, 0, 30)]);
        trip.Planned(plan with { Legs = [walk, .. plan.Legs], MountFirst = false }, 0);
        for (var t = 0.0; t < 30 && trip.Phase != TripPhase.Replanning && !trip.Over; t += 1 / 30.0)
            trip.Tick(new TripSense(t, r.From, 0, Mounted: false, Flying: false, Diving: false, Busy: false));
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Null(trip.Variation.BlockedLanding);
    }

    [Fact]
    public void AReplayLoggedWhenLandingsHeightsAndBowsWereStillDrawnIsRead()
    {
        var read = TripReplay.Read("132 0 0 -150 0 0 0 --range 1 --landing 1.5/0/-2.25 --raise 7.5 --raised-by 3 --bow-side left --exact-landing --seed 5".Split(' '));
        Assert.Equal(new TripVariation(5), read.Variation);
        Assert.True(read.Request.ExactLanding);
    }

    [Fact]
    public void TheLandingApproachStaysStraightOverTheSpot()
    {
        var maps = new Field();
        var r = FromAfar();
        for (var seed = 1; seed <= 5; seed++)
        {
            var flight = Plan(maps, r, new TripVariation(seed)).Legs[0];
            var landing = flight.Points[^1] - new Vector3(0, TripPlanner.Hover, 0);
            // The corner over the landing is where the flight map's way ends, straight above the spot: the last stretch goes
            // straight down onto it, and the stretch into that corner is the flight map's own (pinned).
            Assert.Equal(landing with { Y = 1 }, flight.Points[^2]);
            Assert.Contains(flight.Points.Count - 2, flight.Pinned);
        }
    }

    /// <summary>The mounted character in the air: flies along the trip's heading and pitch, comes down where it is when it lands.</summary>
    private sealed class Pilot(Vector3 at)
    {
        public double T;
        public Vector3 At = at;
        public float Facing;
        public bool Flying = true;
        private double? landAt;

        public void Step(Trip trip, double dt)
        {
            var o = trip.Tick(new TripSense(T, At, Facing, Mounted: true, Flying: Flying, Diving: false, Busy: false));
            if (o.Press == TripPress.Dismount && Flying) landAt ??= T + 0.8;
            if (landAt is { } down && T >= down)
            {
                Flying = false;
                landAt = null;
                At.Y = 0;
            }
            if (o.Move)
            {
                var dir = Heading.Direction(o.Heading);
                var speed = Flying ? 20f : 12f;
                At += (Flying ? new Vector3(dir.X * MathF.Cos(o.Pitch), MathF.Sin(o.Pitch), dir.Z * MathF.Cos(o.Pitch)) : dir) * (speed * (float)dt);
                Facing = o.Heading;
            }
            T += dt;
        }
    }

    [Fact]
    public void TheSimulatedMountComesDownOnItsLandingSpot()
    {
        var maps = new Field();
        var r = new TripRequest(new Vector3(0, 20, -60), Goal, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        for (var seed = 1; seed <= 4; seed++)
        {
            var trip = new Trip(r, seed, openAhead: null);
            var plan = Plan(maps, r, trip.Variation);
            var (landing, _) = Landed(plan);
            var pilot = new Pilot(r.From);
            trip.Planned(plan, 0);
            for (var i = 0; i < 60 * 30 && !trip.Over && pilot.Flying; i++) pilot.Step(trip, 1 / 30.0);
            Assert.False(pilot.Flying, $"seed {seed}: never came down ({trip.Phase} {trip.Failure})");
            Assert.True(Vector2.Distance(new(pilot.At.X, pilot.At.Z), new(landing.X, landing.Z)) <= 1.2f, $"seed {seed}: came down at {pilot.At}, not {landing}");
        }
    }
}
