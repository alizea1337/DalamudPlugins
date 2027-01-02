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
/// A trip asked to land anywhere inside an area (a vista's): the nearest good floor to the point that lies well inside it, or a failure
/// before anything moves. Never a walk, and never a landing beside the area.
/// </summary>
public class NavLandInAreaTests
{
    private static readonly Vector3 Point = new(0, 10, 0);
    private static readonly LandingArea Area = new(new Vector3(0, 10, 0), new Vector3(10, 2, 10), 0, Cylinder: false);

    /// <summary>Flat floor ten up with free air from a yalm over it, wherever the test says so. Walks and flights are straight and counted.</summary>
    private sealed class Field : ITripMaps
    {
        /// <summary>Where there is free air right over the floor; elsewhere the nearest free air is far off.</summary>
        public Func<Vector3, bool> Open = _ => true;
        /// <summary>The floor the ground map has under a point, and the one only the flight map has.</summary>
        public Func<Vector3, float?> Ground = _ => 10f, Solid = _ => null;
        /// <summary>Where something hangs low over the floor, where the game marks it "no landing", where it is the top of water, and what a flight gets to.</summary>
        public Func<Vector3, bool> Low = _ => false, Marked = _ => false, Wet = _ => false, Reaches = _ => true;
        public NavStatus Flight = NavStatus.Ready, GroundStatus = NavStatus.Ready;
        /// <summary>Where the ground isn't built yet.</summary>
        public Func<Vector3, bool> Unbuilt = _ => false;
        public int Walks, Flights;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
        {
            Walks++;
            return Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, new GroundPath(PathEnd.Complete, [from, to], polygons: 2)));
        }

        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(Flight);
        public Vector3? Lift(Vector3 point, AirMode mode) => point;
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => !Open(point) ? point + new Vector3(0, 60, 0) : Low(point) ? point with { Y = 11.5f } : point;
        public Vector3? DiveSurface(Vector3 free) => Wet(free) ? free with { Y = 10 } : null;
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth)
            => Unbuilt(point) ? new(NavStatus.NotReady, null) : new(GroundStatus, GroundStatus == NavStatus.Ready && Ground(point) is { } y && point.Y - y <= depth ? y : null);
        public float? SolidUnder(Vector3 free) => Solid(free);
        public float? FreeHeight(Vector3 from, Vector3 to) => Low(from) ? 0.5f : null;
        public bool NoLanding(Vector3 point) => Marked(point);
        public bool? SmallIsland(Vector3 point) => false;

        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode)
        {
            Flights++;
            return Reaches(to)
                ? new AirPath(AirEnd.Complete, AirReason.None, [new(from, AirMedium.Air), new(to, AirMedium.Air)], Vector3.Distance(from, to), 2)
                : AirPath.None(AirReason.DifferentRegions);
        }
    }

    private static TripRequest FromAfar() => new(new Vector3(0, 10, -150), Point, 1, MayFly: true, MayMount: true, Mounted: false, Flying: false, Diving: false) { LandIn = Area };

    private static TripPlan Plan(ITripMaps maps, TripRequest? r = null, TripVariation? variation = null)
        => TripPlanner.Plan(maps, r ?? FromAfar(), CancellationToken.None, variation: variation ?? TripVariation.ExactMode).GetAwaiter().GetResult();

    private static Vector3 Landed(TripPlan plan)
    {
        Assert.Null(plan.Failure);
        var flight = Assert.Single(plan.Legs);
        Assert.True(flight is { Kind: LegKind.Fly, Land: true }, $"{flight.Kind} land {flight.Land}");
        return flight.Points[^1] - new Vector3(0, TripPlanner.Hover, 0);
    }

    private static void Refused(TripPlan plan, Field maps)
    {
        Assert.NotNull(plan.Failure);
        Assert.False(plan.Retryable || plan.NeedsTiles || plan.Unbuilt);
        Assert.Empty(plan.Legs);
        Assert.Equal(0, maps.Walks);
    }

    [Fact]
    public void AFloorEightYalmsOffThePointInsideTheAreaIsLandedOn()
    {
        var maps = new Field { Open = p => p.X >= 8 };
        Assert.Equal(new Vector3(8, 10, 0), Landed(Plan(maps)));
        Assert.Equal(0, maps.Walks);
    }

    [Fact]
    public void ThePointItselfIsLandedOnWhereItIsFree() => Assert.Equal(Point, Landed(Plan(new Field())));

    [Fact]
    public void WithNothingInTheAreaToLandOnTheTripFailsThoughAWalkWouldGetNear()
    {
        var maps = new Field { Open = p => MathF.Abs(p.X) > 10 || MathF.Abs(p.Z) > 10 };
        Refused(Plan(maps), maps);
    }

    [Fact]
    public void AFloorOnlyTheFlightMapKnowsCounts()
    {
        var maps = new Field { Ground = _ => null, Solid = p => p.X >= 3 ? 11f : null };
        Assert.Equal(new Vector3(3, 11, 0), Landed(Plan(maps)));
    }

    [Fact]
    public void TheTopOfWaterIsNoFloor()
    {
        var maps = new Field { Ground = _ => null, Solid = _ => 10f, Wet = _ => true };
        Refused(Plan(maps), maps);
    }

    [Theory]
    [InlineData(9.5f, true)]
    [InlineData(10f, false)]
    public void AFloorAtTheAreasEdgeIsLeftOut(float from, bool lands)
    {
        var maps = new Field { Open = p => p.X >= from };
        if (lands) Assert.Equal(new Vector3(from, 10, 0), Landed(Plan(maps)));
        else Refused(Plan(maps), maps);
    }

    [Theory]
    [InlineData(8.5f, true)]
    [InlineData(8.1f, false)]
    [InlineData(5f, false)]
    public void AFloorBelowTheAreaIsLeftOut(float floor, bool lands)
    {
        var maps = new Field { Ground = _ => floor };
        if (lands) Assert.Equal(new Vector3(0, floor, 0), Landed(Plan(maps)));
        else Refused(Plan(maps), maps);
    }

    [Fact]
    public void ATightPlaceIsTakenOnlyWhereThereIsNoRoomyOne()
    {
        Assert.Equal(new Vector3(6, 10, 0), Landed(Plan(new Field { Low = p => p.X < 6, Open = p => p.Z == 0 && p.X >= 0 })));
        Assert.Equal(Point, Landed(Plan(new Field { Low = _ => true })));
    }

    [Fact]
    public void FloorMarkedNoLandingIsTakenOnlyWhereThereIsNoOther()
    {
        var varied = new TripVariation(1);
        var landing = Landed(Plan(new Field { Marked = p => p.X < 2, Open = p => p.Z == 0 && p.X >= 0 }, variation: varied));
        Assert.InRange(landing.X, 2f, 5f);
        Assert.Equal(Point, Landed(Plan(new Field { Marked = _ => true }, variation: varied)));
    }

    [Fact]
    public void ALandingTheGameRefusedIsNotTakenAgain()
    {
        var landing = Landed(Plan(new Field(), variation: new TripVariation(1) { RefusedKnown = [Point] }));
        Assert.True(Vector3.Distance(landing, Point) >= LandingChoice.AwayFromRefused, $"lands at {landing}");
        // Refused all over the area on earlier days: asked once more rather than given up for two weeks. Not where the game has just refused it.
        var all = new List<Vector3>();
        for (var x = -10; x <= 10; x += 2)
            for (var z = -10; z <= 10; z += 2) all.Add(new Vector3(x, 10, z));
        Assert.Equal(Point, Landed(Plan(new Field(), variation: new TripVariation(1) { RefusedKnown = all })));
        var small = FromAfar() with { LandIn = Area with { Half = new Vector3(2, 2, 2) } };
        var maps = new Field();
        Refused(Plan(maps, small, new TripVariation(1) { RefusedKnown = all, RefusedBefore = Point }), maps);
    }

    [Fact]
    public void ARequestInTheAirAndOneOnTheGroundPlanTheSameLanding()
    {
        var open = (Vector3 p) => p.X >= 4 && p.Z <= -3;
        var landing = Landed(Plan(new Field { Open = open }));
        var r = FromAfar() with { From = new Vector3(0, 40, -150), Mounted = true, Flying = true };
        Assert.Equal(landing, Landed(Plan(new Field { Open = open }, r)));
    }

    [Fact]
    public void InTheAirWithNothingInTheAreaItComesDownNowhereElse()
    {
        var maps = new Field { Open = _ => false };
        Refused(Plan(maps, FromAfar() with { From = new Vector3(0, 40, -150), Mounted = true, Flying = true }), maps);
    }

    [Fact]
    public void WhereItMayNotFlyItFailsRatherThanWalking()
    {
        var maps = new Field();
        Refused(Plan(maps, FromAfar() with { MayFly = false }), maps);
    }

    [Fact]
    public void AtMostSixLandingsAreFlownTo()
    {
        var maps = new Field { Reaches = _ => false };
        Refused(Plan(maps, FromAfar() with { From = new Vector3(0, 40, -150), Mounted = true, Flying = true }), maps);
        Assert.Equal(TripPlanner.LandingChecks, maps.Flights);
    }

    [Theory]
    [InlineData(NavStatus.NotReady, NavStatus.Ready)]
    [InlineData(NavStatus.Ready, NavStatus.NotReady)]
    public void AMapStillBeingMadeIsNoRefusal(NavStatus flight, NavStatus ground)
    {
        var plan = Plan(new Field { Flight = flight, GroundStatus = ground });
        Assert.NotNull(plan.Failure);
        Assert.Empty(plan.Legs);
        Assert.True(plan.Retryable || plan.NeedsTiles || plan.Unbuilt);
    }

    [Theory]
    [InlineData(false, "--land-in 0.5,10,-3.25,10,2,7.5,0.7,box")]
    [InlineData(true, "--land-in 0.5,10,-3.25,10,2,7.5,0.7,cylinder")]
    public void TheAreaIsWrittenIntoAReplayLineAndReadBack(bool cylinder, string written)
    {
        var r = FromAfar() with { LandIn = new LandingArea(new Vector3(0.5f, 10, -3.25f), new Vector3(10, 2, 7.5f), 0.7f, cylinder) };
        var line = TripReplay.Arguments(132, r, new TripVariation(1), null);
        Assert.Contains(written, line);
        Assert.Equal(r, TripReplay.Read(line.Split(' ')).Request with { Occupied = r.Occupied });
        Assert.Empty(TripReplay.Unknown(line.Split(' '), new HashSet<string>()));
        Assert.DoesNotContain("--land-in", TripReplay.Arguments(132, r with { LandIn = null }, new TripVariation(1), null));
    }

    [Theory]
    [InlineData("1,2,3,4,5,6,7")]
    [InlineData("1,2,3,4,5,6,7,ball")]
    [InlineData("1,2,x,4,5,6,7,box")]
    public void AnAreaThatCannotBeReadIsSaid(string text)
        => Assert.Throws<FormatException>(() => TripReplay.Read($"132 0 0 0 1 2 3 --land-in {text}".Split(' ')));

    [Fact]
    public void ATripIntoAnotherAreaIsANewTrip()
    {
        var driver = new TripDriver(seed: 1);
        var r = FromAfar();
        Assert.Equal(GoResult.Started, driver.Go(r, 132, 0).Result);
        Assert.Equal(GoResult.Same, driver.Go(r, 132, 0.1).Result);
        Assert.Equal(GoResult.Started, driver.Go(r with { LandIn = null }, 132, 0.2).Result);
        Assert.Equal(GoResult.Started, driver.Go(r, 132, 0.3).Result);
        Assert.Equal(GoResult.Started, driver.Go(r with { LandIn = Area with { Yaw = 1 } }, 132, 0.4, redirect: true).Result);
    }

    [Fact]
    public void ABeamTooNarrowForTheGroundMapIsLandedOnInTheRealMaps()
    {
        // A tower with a beam beside it: too narrow for the ground map, a floor to the flight map.
        var beam = new Vector3(14, 20, 0);
        var scene = new ZoneScene.Builder().Floor(-60, -60, 60, 60, 0).Block(new Vector3(-6, 0, -4), new Vector3(6, 30, 4))
            .Block(new Vector3(6, 19.5f, -0.4f), new Vector3(22, 20, 0.4f)).Build();
        var settings = GroundSettings.Game;
        using var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        var maps = new LoadedTripMaps(ground, AirMapBuilder.Build(scene), ZoneFixes.Empty);
        var area = new LandingArea(beam, new Vector3(5, 1.5f, 3), 0, Cylinder: false);

        var landing = Landed(Plan(maps, new TripRequest(new Vector3(40, 0, 40), beam, 1, MayFly: true, MayMount: true, Mounted: true, Flying: false, Diving: false) { LandIn = area }));

        Assert.True(area.Contains(landing), $"lands at {landing}");
        Assert.InRange(landing.Y, 19.5f, 20.5f);
        Assert.Null(maps.GroundUnder(landing + new Vector3(0, 2, 0), 4).Value);
    }

    private static LoadedTripMaps Real(ZoneScene.Builder builder, out GroundMap ground)
    {
        var scene = builder.Build();
        var settings = GroundSettings.Game;
        ground = new GroundMap(settings);
        var tiles = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(tiles.Build(scene, tile));
        return new LoadedTripMaps(ground, AirMapBuilder.Build(scene), ZoneFixes.Empty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithSomeoneOnANarrowPlankTheFlightStillComesDownOnThePlank(bool occupied)
    {
        // A plank too small for the ground map over a street twenty yalms down. To the flight map the free space beside it seems to stand
        // on the plank's height too, a few yalms round.
        var plank = new Vector3(14, 20, 0);
        var maps = Real(new ZoneScene.Builder().Floor(-60, -60, 60, 60, 0).Block(new Vector3(13, 19.5f, -1), new Vector3(15, 20, 1)), out var ground);
        using var owned = ground;
        var r = new TripRequest(new Vector3(40, 0, 40), plank, 1, MayFly: true, MayMount: true, Mounted: true, Flying: false, Diving: false)
            { LandIn = new LandingArea(plank, new Vector3(4, 1.5f, 4), 0, Cylinder: false), Occupied = occupied ? [plank] : [] };

        var landing = Landed(Plan(maps, r, new TripVariation(1)));

        Assert.InRange(landing.X, 13, 15);
        Assert.InRange(landing.Z, -1, 1);
    }

    [Theory]
    [InlineData(Surfaces.Water, -5f)]
    [InlineData(Surfaces.Water | Surfaces.Switched, 2.2f)]
    public void WaterTooShallowToDiveIntoOrOnlySwumOnIsNoFloorInTheRealMaps(ulong water, float bed)
    {
        // A dry ledge with the point under a roof, and water beside it inside the area: to the flight map its top is solid.
        var point = new Vector3(0, 5, 0);
        var maps = Real(new ZoneScene.Builder().Floor(-60, -60, 60, 60, 5, water).Floor(-60, -60, 60, 60, bed)
            .Block(new Vector3(-3, 4, -3), new Vector3(3, 5.2f, 3)).Block(new Vector3(-5, 8, -5), new Vector3(5, 9, 5)), out var ground);
        using var owned = ground;
        var over = point + new Vector3(8, 3, 0);
        Assert.NotNull(maps.AirNear(over, AirMode.Fly, over));
        Assert.Null(maps.GroundUnder(over, 6).Value);
        Assert.Null(maps.DiveSurface(over));
        Assert.Null(maps.SolidUnder(over));

        var plan = Plan(maps, new TripRequest(new Vector3(40, 5, 40), point, 1, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false)
            { LandIn = new LandingArea(point, new Vector3(12, 2, 12), 0, Cylinder: false) });

        Assert.NotNull(plan.Failure);
        Assert.Empty(plan.Legs);
    }

    [Fact]
    public void APlankTwoYalmsOverWaterIsAFloorInTheRealMaps()
    {
        var plank = new Vector3(14, 7, 0);
        var maps = Real(new ZoneScene.Builder().Floor(-60, -60, 60, 60, 5, Surfaces.Water).Floor(-60, -60, 60, 60, -5)
            .Block(new Vector3(8, 6.8f, -0.4f), new Vector3(20, 7, 0.4f)), out var ground);
        using var owned = ground;
        var over = plank + new Vector3(0, 2, 0);
        Assert.Null(maps.GroundUnder(over, 6).Value);
        Assert.True(maps.SolidUnder(over) is > 6.5f and < 7.5f, $"floor {maps.SolidUnder(over)}, top {ground.HeightAt(over.X, over.Z, 7, 4)}");
    }

    [Fact]
    public void GroundTheMapKnowsComesBeforeAFloorOnlyTheFlightMapHas()
    {
        var maps = new Field { Ground = p => p.X >= 6 ? 10f : null, Solid = _ => 10f };
        Assert.Equal(new Vector3(6, 10, 0), Landed(Plan(maps)));
        // And is not waited for where no flight gets to it.
        maps.Reaches = p => p.X < 6;
        Assert.Equal(Point, Landed(Plan(maps)));
    }

    [Fact]
    public void GroundTheMapKnowsWithSomeoneOnItComesBeforeTheAirBesideIt()
    {
        // A ledge two yalms wide with another player in the middle: past its edge only the flight map still says floor.
        var onIt = (Vector3 p) => MathF.Abs(p.X) <= 1 && MathF.Abs(p.Z) <= 1;
        var maps = new Field { Ground = p => onIt(p) ? 10f : null, Solid = _ => 10f };
        var landing = Landed(Plan(maps, FromAfar() with { Occupied = [Point] }, new TripVariation(1)));
        Assert.True(onIt(landing), $"lands at {landing}");
    }

    [Fact]
    public void ALedgeMarkedAllOverComesBeforeTheAirBesideIt()
    {
        var within = (Vector3 p, float reach) => MathF.Abs(p.X) <= reach && MathF.Abs(p.Z) <= reach;
        var maps = new Field { Ground = p => within(p, 1) ? 10f : null, Solid = p => within(p, 2.5f) ? 10f : null, Marked = p => within(p, 1) };
        Assert.Equal(Point, Landed(Plan(maps, variation: new TripVariation(1))));
        // A rock of its own farther off is another matter: a good floor.
        maps.Solid = p => within(p, 2.5f) || p.X >= 5 ? 10f : null;
        Assert.Equal(new Vector3(5, 10, 0), Landed(Plan(maps, variation: new TripVariation(1))));
    }

    [Fact]
    public void WaitingForTheMapIsNoReasonToTryARefusedLandingAgain()
    {
        var maps = new Field { Ground = p => p.X >= 6 ? null : 10f, Unbuilt = p => p.X >= 6 };
        var r = FromAfar() with { LandIn = Area with { Half = new Vector3(8, 2, 2) } };
        var refused = new List<Vector3>();
        for (var x = -8; x <= 6; x += 2) refused.Add(new Vector3(x, 10, 0));
        var plan = Plan(maps, r, new TripVariation(1) { RefusedKnown = refused });
        Assert.NotNull(plan.Failure);
        Assert.True(plan.Retryable);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AGoodFloorOnlyTheFlightMapHasComesBeforeMarkedOrOverhungGround(bool marked)
    {
        var known = (Vector3 p) => p.X >= 6;
        var maps = new Field { Ground = p => known(p) ? 10f : null, Solid = _ => 10f, Marked = p => marked && known(p), Low = p => !marked && known(p) };
        Assert.Equal(Point, Landed(Plan(maps, variation: new TripVariation(1))));
        // With no good floor anywhere, the ground the map knows comes first again.
        maps.Marked = _ => marked;
        maps.Low = _ => !marked;
        Assert.Equal(new Vector3(6, 10, 0), Landed(Plan(maps, variation: new TripVariation(1))));
    }
}
