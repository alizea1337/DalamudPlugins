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
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// A goal that stands on no ground of the map, with ground inside the trip's range round it: a city aetheryte's crystal, whose
/// base is about 4.5 yalms in radius, so the plaza's walkable ground starts further out than the ground map puts a goal on the
/// ground (3 yalms across). The trip aims for the nearest ground within its range that is joined to the character's, on foot and
/// by a flight that lands; an exact standing spot stays exact, and a range the ground doesn't reach still fails.
/// </summary>
public class NavGroundlessGoalTests
{
    private static ZoneScene RoofBesideStreet(float height) => new ZoneScene.Builder()
        .Floor(-60, -10, -40, 10, 0)
        .Floor(-8, -5, 0, 5, height)
        .Floor(0.3f, -10, 20, 10, 0)
        .Block(new Vector3(0, 0, -12), new Vector3(0.3f, 9, 12)).Build();

    [Fact]
    public void TheGroundMapLeavesTheWalkFromASideRoofToTheStreetIncomplete()
    {
        // Inside the map's 2.5-yalm vertical search for an alternative floor.
        using var ground = Ground(RoofBesideStreet(2));
        var path = ground.FindPath(new Vector3(-5, 2, 0), Vector3.UnitX);
        Assert.Equal(PathEnd.Unreachable, path.End);
        Assert.True(path.Corners[^1].X < 0);
    }

    [Fact]
    public async Task ACompleteWalkToTheUpperDeckCannotBoardTheLiftBelowIt()
    {
        // The lower deck stops short of the marker, so the closest mapped floor is directly above it.
        var scene = new ZoneScene.Builder()
            .Floor(-10, -5, -5, 5, 0)
            .Floor(-10, -5, 10, 5, 3.6f).Build();
        using var ground = Ground(scene);
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var from = new Vector3(-5, 3.6f, 0);
        var lift = new NavLink(1, 1, LinkTableKind.Lift, new(LinkTrigger.Pad, 1), Vector3.Zero,
            new Vector3(230, 0, 0), 0, 0, 0, 0, [], false, 0, false, 0, "");
        var approach = ground.FindPath(from, lift.From);
        Assert.Equal(PathEnd.Complete, approach.End);
        Assert.True(Across(approach.Corners[^1], lift.From) <= 0.05f);
        Assert.True(approach.Corners[^1].Y - lift.From.Y > LinkPlanner.HolderReach);

        var walks = new TripPlanner.MapWalks(maps, TripPlanner.BesideRise);
        var boarding = await walks.WalkToHolder(from, lift, LinkPlanner.HolderReach, 0, default);
        Assert.Null(boarding.Way);
    }

    [Theory]
    [InlineData(2.2f)]
    [InlineData(2.7f)]
    public async Task OnlyTheLiftCanBeBoardedOnThePlatformDirectlyOverItsMarker(float height)
    {
        var scene = new ZoneScene.Builder()
            .Floor(-10, -5, 10, 5, 0)
            .Floor(-10, -5, 10, 5, height)
            .Floor(200, -30, 260, 30, 0).Build();
        using var ground = Ground(scene);
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var request = OnFoot(new Vector3(-5, height, 0), 1) with { To = new Vector3(240, 0, 10), WalkOff = false };
        var lift = new NavLink(1, 1, LinkTableKind.Lift, new(LinkTrigger.Pad, 1), Vector3.Zero,
            new Vector3(230, 0, 0), 0, 0, 0, 0, [], false, 0, false, 0, "");
        var approach = ground.FindPath(request.From, lift.From);
        // The lower platform is within the map's search for a joined substitute.
        Assert.Equal(height > 2.5f ? PathEnd.Unreachable : PathEnd.Complete, approach.End);
        Assert.True(ground.SmallIsland(approach.Corners[^1]));
        Assert.InRange(Vector3.Distance(approach.Corners[^1], lift.From), 2f, LinkPlanner.HolderReach);

        var plan = await TripPlanner.Plan(maps, request, default, [lift]);
        Assert.Null(plan.Failure);
        Assert.Contains(plan.Legs, leg => leg.Link == lift);

        // The same coordinates don't make a crystal below the platform usable.
        var crystal = Hop(LinkTrigger.Aetheryte) with { From = lift.From };
        var fromRoof = await TripPlanner.Plan(maps, request, default, [crystal]);
        Assert.NotNull(fromRoof.Failure);

        // A lift departing at the same position must not lend its boarding rule to the crystal.
        var shared = await TripPlanner.Plan(maps, request, default, [crystal, lift with { To = request.From }]);
        Assert.NotNull(shared.Failure);

        // Even a single holder can offer rides with different boarding rules. Only the lift is usable.
        var other = lift with { Id = 2, Kind = LinkTableKind.Teleporter };
        var liftFirst = await TripPlanner.Plan(maps, request, default, [lift with { To = request.From }, other]);
        Assert.NotNull(liftFirst.Failure);
        var liftLast = await TripPlanner.Plan(maps, request, default, [other with { To = request.From }, lift]);
        Assert.Null(liftLast.Failure);
        Assert.Contains(liftLast.Legs, leg => leg.Link == lift);
    }

    [Theory]
    [InlineData(2.0f)]
    [InlineData(2.6f)]
    public async Task AShortLiftRideDoesNotMakeTheRoofBesideTheGoalAValidDestination(float height)
    {
        using var ground = Ground(RoofBesideStreet(height));
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var roof = new Vector3(-5, height, 0);
        var request = OnFoot(new Vector3(-50, 0, 0), 2.5f) with { To = Vector3.UnitX, WalkOff = false };
        var lift = new NavLink(1, 1, LinkTableKind.Lift, new(LinkTrigger.Pad, 1), request.From + Vector3.UnitX,
            roof, 0, 0, 0, 0, [], false, 0, false, 0, "");

        var direct = await TripPlanner.Plan(maps, request with { From = roof }, default);
        var viaLift = await TripPlanner.Plan(maps, request, default, [lift]);
        Assert.NotNull(direct.Failure);
        Assert.NotNull(viaLift.Failure);

        // A lift to the street still works, including when the goal itself is raised.
        var street = lift with { To = new Vector3(8, 0, 0) };
        var reachable = await TripPlanner.Plan(maps, request with { To = new Vector3(2, 2, 0) }, default, [street]);
        Assert.Null(reachable.Failure);
        Assert.Contains(reachable.Legs, leg => leg.Link == street);
    }

    /// <summary>
    /// A plaza 120 yalms square with the crystal's base in its middle: a block 8 yalms across and 10 high standing in a gap of the
    /// floor, so its top is out of the goal's reach up or down, nothing under it is ground, and the plaza's ground starts about 4.5
    /// yalms from the middle (the map keeps half a yalm off walls).
    /// </summary>
    private static ZoneScene Plaza() => new ZoneScene.Builder()
        .Floor(-60, -60, -4, 60, 0)
        .Floor(4, -60, 60, 60, 0)
        .Floor(-4, -60, 4, -4, 0)
        .Floor(-4, 4, 4, 60, 0)
        .Block(new Vector3(-4, 0, -4), new Vector3(4, 10, 4))
        .Build();

    /// <summary>The crystal's position as the game's data gives it: over the base's middle, 2.2 yalms above the plaza.</summary>
    private static readonly Vector3 Crystal = new(0, 2.2f, 0);

    private static GroundMap Ground(ZoneScene scene)
    {
        var settings = GroundSettings.Game;
        var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        return ground;
    }

    private static TripRequest OnFoot(Vector3 from, float range)
        => new(from, Crystal, range, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);

    private static TripPlan Plan(ITripMaps maps, TripRequest r)
        => TripPlanner.Plan(maps, r, CancellationToken.None, variation: TripVariation.ExactMode).GetAwaiter().GetResult();

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    [Fact]
    public void AWalkToAGoalOnNoGroundEndsOnTheGroundInsideTheRange()
    {
        using var ground = Ground(Plaza());
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var plan = Plan(maps, OnFoot(new Vector3(-30, 0, 3), 5));
        Assert.Null(plan.Failure);
        var end = plan.Legs[^1].Points[^1];
        Assert.InRange(Across(end, Crystal), 4f, 5f);
        Assert.True(TripPlanner.GetsThere(end, Crystal, 5), $"the way ends at {end}, not within the range of the crystal");
        Assert.NotNull(plan.StandIn);
        Assert.Contains("aimed at the ground", RouteChoice.Line(plan));
        // From the other side: the ground nearest the goal on that side, not round the base.
        var other = Plan(maps, OnFoot(new Vector3(30, 0, -2), 5));
        Assert.Null(other.Failure);
        Assert.True(other.Legs[^1].Points[^1].X > 0);
    }

    /// <summary>
    /// The plaza with the crystal, and a second floor far off that no walk reaches; the town's aethernet joins them. The crystal is a
    /// stop of it: the search's walk to it ends on the plaza's ground inside the crystal's reach (its base keeps the ground about 4.5
    /// yalms off here, 8.2 in Solution Nine), not within the 3 yalms of a shard or an NPC, so the hop is taken from it.
    /// </summary>
    /// <param name="half">Half the base's width: the plaza's ground starts about half a yalm further out.</param>
    private static ZoneScene PlazaAndIsland(float half = 4) => new ZoneScene.Builder()
        .Floor(-60, -60, -half, 60, 0)
        .Floor(half, -60, 60, 60, 0)
        .Floor(-half, -60, half, -half, 0)
        .Floor(-half, half, half, 60, 0)
        .Block(new Vector3(-half, 0, -half), new Vector3(half, 10, half))
        .Floor(200, -30, 260, 30, 0)
        .Build();

    private static TripPlan HopPlan(float half, LinkTrigger trigger = LinkTrigger.Aetheryte)
    {
        using var ground = Ground(PlazaAndIsland(half));
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var r = new TripRequest(new Vector3(-20, 0, 3), new Vector3(240, 0, 10), 1, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);
        return TripPlanner.Plan(maps, r, CancellationToken.None, new[] { Hop(trigger) }, TripVariation.ExactMode).GetAwaiter().GetResult();
    }

    /// <summary>Solution Nine's kind: the base keeps the plaza's ground 8.2 yalms off its middle; the hop is still taken from there.</summary>
    [Fact]
    public void TheHopFromACrystalWhoseGroundStartsEightYalmsOffIsTaken()
    {
        var plan = HopPlan(7.7f);
        Assert.Null(plan.Failure);
        var legs = plan.Legs.ToList();
        var hop = legs.FindIndex(l => l.Kind == LegKind.Link);
        Assert.True(hop > 0, "no hop on the way");
        Assert.InRange(Across(legs[hop - 1].Points[^1], Crystal), 8f, LinkPlanner.CrystalReach);
    }

    /// <summary>A base wider than the crystal's reach: no walk ends near enough to take the hop, so there is no way.</summary>
    [Fact]
    public void ACrystalWhoseGroundStartsBeyondItsReachIsNoHop()
    {
        var plan = HopPlan(9.5f);
        Assert.NotNull(plan.Failure);
        Assert.DoesNotContain(plan.Legs, l => l.Kind == LegKind.Link);
    }

    [Theory]
    [InlineData(1f)] // The roof is close enough to be offered as a substitute.
    [InlineData(5f)] // Only the last-resort walk is within crystal range.
    public async Task ACrystalAcrossAWallCannotBeUsedFromASideRoof(float crystalX)
    {
        var scene = new ZoneScene.Builder()
            .Floor(-8, -5, 0, 5, 2.6f)
            .Floor(0.3f, -10, 20, 10, 0)
            .Block(new Vector3(0, 0, -12), new Vector3(0.3f, 9, 12))
            .Floor(200, -30, 260, 30, 0).Build();
        using var ground = Ground(scene);
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var request = OnFoot(new Vector3(-5, 2.6f, 0), 1) with { To = new Vector3(240, 0, 10), WalkOff = false };
        var hop = Hop(LinkTrigger.Aetheryte) with { From = new Vector3(crystalX, 0, 0) };
        var plan = await TripPlanner.Plan(maps, request, default, [hop]);
        Assert.NotNull(plan.Failure);
        Assert.DoesNotContain(plan.Legs, leg => leg.Link != null);

        var pad = hop with { Kind = LinkTableKind.Lift, Holder = new(LinkTrigger.Pad, 1) };
        var viaPad = await TripPlanner.Plan(maps, request, default, [pad]);
        Assert.NotNull(viaPad.Failure);
    }

    private static NavLink Hop(LinkTrigger trigger)
        => new(0x8000_0001u, 128, LinkTableKind.Shard, new LinkHolder(trigger, 8), Crystal, new Vector3(230, 0, 0), 0, 2, 102, 0,
            Array.Empty<uint>(), false, 0, false, 1, "");

    [Fact]
    public async Task TheHopFromATownsCrystalStartsOnTheGroundWithinItsReach()
    {
        using var ground = Ground(PlazaAndIsland());
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var r = new TripRequest(new Vector3(-20, 0, 3), new Vector3(240, 0, 10), 1, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);

        var plan = await TripPlanner.Plan(maps, r, CancellationToken.None, new[] { Hop(LinkTrigger.Aetheryte) }, TripVariation.ExactMode);

        Assert.Null(plan.Failure);
        var legs = plan.Legs.ToList();
        var hop = legs.FindIndex(l => l.Kind == LegKind.Link);
        Assert.True(hop > 0, "no hop on the way");
        var start = legs[hop - 1].Points[^1];
        Assert.InRange(Across(start, Crystal), 4f, LinkPlanner.CrystalReach);
        Assert.True(plan.Legs[^1].Points[^1].X > 200, $"the way ends at {plan.Legs[^1].Points[^1]}");
    }

    /// <summary>
    /// Kugane's kind: the base is low, so its own top (a small island the plaza doesn't join) is the ground nearest the crystal and the
    /// plain walk ends at the base's foot, short of it: the hop is still taken from the plaza within the crystal's reach.
    /// </summary>
    [Fact]
    public async Task TheHopFromACrystalOnALowBaseStartsAtTheBasesFoot()
    {
        var scene = new ZoneScene.Builder()
            .Floor(-60, -60, -4, 60, 0)
            .Floor(4, -60, 60, 60, 0)
            .Floor(-4, -60, 4, -4, 0)
            .Floor(-4, 4, 4, 60, 0)
            .Block(new Vector3(-4, 0, -4), new Vector3(4, 2, 4))
            .Floor(200, -30, 260, 30, 0)
            .Build();
        using var ground = Ground(scene);
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var r = new TripRequest(new Vector3(-20, 0, 3), new Vector3(240, 0, 10), 1, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);

        var plan = await TripPlanner.Plan(maps, r, CancellationToken.None, new[] { Hop(LinkTrigger.Aetheryte) }, TripVariation.ExactMode);

        Assert.Null(plan.Failure);
        var legs = plan.Legs.ToList();
        var hop = legs.FindIndex(l => l.Kind == LegKind.Link);
        Assert.True(hop > 0, "no hop on the way");
        var start = legs[hop - 1].Points[^1];
        Assert.True(start.Y < 1f, $"the walk ends on the base's top at {start}");
        Assert.InRange(Across(start, Crystal), 4f, LinkPlanner.CrystalReach);
    }

    [Fact]
    public async Task AnNpcOrObjectStandingOnNoGroundIsStillReachedOnlyWithinThreeYalms()
    {
        using var ground = Ground(PlazaAndIsland());
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var r = new TripRequest(new Vector3(-20, 0, 3), new Vector3(240, 0, 10), 1, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);

        var plan = await TripPlanner.Plan(maps, r, CancellationToken.None, new[] { Hop(LinkTrigger.Npc) }, TripVariation.ExactMode);

        Assert.NotNull(plan.Failure);
    }

    [Fact]
    public void AnExactStandingSpotOrARangeTheGroundDoesntReachStillFails()
    {
        using var ground = Ground(Plaza());
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        Assert.NotNull(Plan(maps, OnFoot(new Vector3(-30, 0, 3), 5) with { PreciseEnd = true }).Failure);
        Assert.NotNull(Plan(maps, OnFoot(new Vector3(-30, 0, 3), 3)).Failure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnNpcOnNoGroundIsOutOfAUsualWalksRangeAndInTheReachOfATalk(bool mayFly)
    {
        var scene = Plaza();
        using var ground = Ground(scene);
        var maps = new LoadedTripMaps(ground, mayFly ? AirMapBuilder.Build(scene) : null, ZoneFixes.Empty);
        var usual = OnFoot(new Vector3(-50, 0, -50), 2) with { MayFly = mayFly, MayMount = mayFly, Mounted = mayFly };
        var failed = Plan(maps, usual);
        Assert.NotNull(failed.Failure);
        Assert.True(failed.GoalOffGround, failed.Failure);
        var wider = Plan(maps, usual with { Range = TravelLeg.TalkReach });
        Assert.Null(wider.Failure);
        var end = wider.Legs[^1].Points[^1];
        // A flight that lands right in reach is steered to a little over the ground it lands on.
        if (wider.Legs[^1] is { Kind: LegKind.Fly, Land: true }) end.Y -= TripPlanner.Hover;
        Assert.InRange(Across(end, Crystal), 4f, 5.5f);
        Assert.True(end.Y < 1f, $"the way ends at {end}, off the plaza's ground");
    }

    [Fact]
    public async Task AGoalWithGroundUnderItIsPlannedAsBefore()
    {
        using var ground = Ground(Plaza());
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var beside = new Vector3(-10, 0, 0);
        var plan = await TripPlanner.Plan(maps, OnFoot(new Vector3(-30, 0, 3), 5) with { To = beside }, CancellationToken.None, variation: TripVariation.ExactMode);
        Assert.Null(plan.Failure);
        Assert.Null(plan.StandIn);
    }

    [Fact]
    public void AFlightThatLandsLandsOnTheGroundInsideTheRange()
    {
        var scene = Plaza();
        using var ground = Ground(scene);
        var maps = new LoadedTripMaps(ground, AirMapBuilder.Build(scene), ZoneFixes.Empty);
        var r = new TripRequest(new Vector3(-50, 0, -50), Crystal, 5, MayFly: true, MayMount: true, Mounted: true, Flying: false, Diving: false);
        var plan = Plan(maps, r);
        Assert.Null(plan.Failure);
        Assert.Contains(plan.Legs, l => l.Kind == LegKind.Fly);
        var end = plan.Legs[^1].Points[^1];
        Assert.True(TripPlanner.GetsThere(end, Crystal, 5), $"the way ends at {end}, not within the range of the crystal");
        Assert.True(end.Y < 1f, $"the way ends at {end}, off the plaza's ground");
    }

    [Fact]
    public void GroundBehindAWallIsNoStandIn()
    {
        // A wall 3 yalms west of the base, ground between them and beyond it: the line from beyond the wall to the crystal leaves the
        // ground and meets it again (the strip) before the goal, so only the strip and the base's other sides are stand-ins.
        var scene = new ZoneScene.Builder()
            .Floor(-60, -60, -4, 60, 0).Floor(4, -60, 60, 60, 0).Floor(-4, -60, 4, -4, 0).Floor(-4, 4, 4, 60, 0)
            .Block(new Vector3(-4, 0, -4), new Vector3(4, 10, 4))
            .Block(new Vector3(-7.6f, 0, -30), new Vector3(-7, 6, 30))
            .Build();
        using var ground = Ground(scene);
        var from = new Vector3(-30, 0, 3);
        var points = ground.StandIns(Crystal, 9, 3, from, Crystal + new Vector3(-1, 0, 0), 10);
        Assert.NotEmpty(points);
        Assert.All(points, p => Assert.True(p.X > -7, $"{p} lies behind the wall"));
        Assert.True(points[0].X < -4, $"the character's side first, got {points[0]}");
    }

    /// <summary>The lab's maps, with stand-ins handed in first that the character can't get to (an island of their own).</summary>
    private sealed class FirstUnreachable(LoadedTripMaps maps, params Vector3[] first) : ITripMaps
    {
        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel) => maps.Walk(from, to, cancel);
        public Task<NavStatus> FlightReady(CancellationToken cancel) => maps.FlightReady(cancel);
        public Vector3? Lift(Vector3 point, AirMode mode) => maps.Lift(point, mode);
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => maps.AirNear(point, mode, from);
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => maps.Fly(from, to, mode);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => maps.GroundUnder(point, depth);
        public bool? SmallIsland(Vector3 point) => maps.SmallIsland(point);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => maps.GroundTurnClear(from, to);
        public Vector3? JoinedGroundNear(Vector3 point, float across, float rise, Vector3 from) => maps.JoinedGroundNear(point, across, rise, from);
        public IReadOnlyList<Vector3> StandIns(Vector3 goal, float range, float rise, Vector3 from, Vector3 lean, int most)
            => [.. first, .. maps.StandIns(goal, range, rise, from, lean, most)];
    }

    /// <summary>The plaza with an island of ground of its own north-east of the base, inside the range.</summary>
    private static ZoneScene PlazaWithIsland() => new ZoneScene.Builder()
        .Floor(-60, -60, -4, 60, 0).Floor(4, -60, 60, 60, 0).Floor(-4, -60, 4, -4, 0).Floor(-4, 4, 4, 60, 0)
        .Block(new Vector3(-4, 0, -4), new Vector3(4, 10, 4))
        .Floor(1, 1.5f, 3, 3, 12)
        .Build();

    [Fact]
    public void AStandInTheCharacterCantGetToIsPassedOverAndNoneLeftGivesThePlansOwnFailure()
    {
        using var ground = Ground(PlazaWithIsland());
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var island = new Vector3(2, 1.5f, 2);
        var asked = OnFoot(new Vector3(-30, 0, 3), 5) with { Rise = 12 };
        // The island first: no way up to it; the next stand-in is planned to and reached.
        var plan = Plan(new FirstUnreachable(maps, island), asked);
        Assert.Null(plan.Failure);
        Assert.NotEqual(island, plan.StandIn);
        Assert.True(TripPlanner.GetsThere(plan.Legs[^1].Points[^1], Crystal, 5, 12));
        // Only stand-ins nobody gets to: the plan's own failure about the goal, not one about a stand-in.
        var none = Plan(new OnlyThese(maps, island), asked);
        Assert.Equal(Plan(new OnlyThese(maps), asked).Failure, none.Failure);
        Assert.Contains("the map has no ground near it", none.Failure);
    }

    /// <summary>The lab's maps with exactly these stand-ins.</summary>
    private sealed class OnlyThese(LoadedTripMaps maps, params Vector3[] only) : ITripMaps
    {
        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel) => maps.Walk(from, to, cancel);
        public Task<NavStatus> FlightReady(CancellationToken cancel) => maps.FlightReady(cancel);
        public Vector3? Lift(Vector3 point, AirMode mode) => maps.Lift(point, mode);
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => maps.AirNear(point, mode, from);
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => maps.Fly(from, to, mode);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => maps.GroundUnder(point, depth);
        public bool? SmallIsland(Vector3 point) => maps.SmallIsland(point);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => maps.GroundTurnClear(from, to);
        public Vector3? JoinedGroundNear(Vector3 point, float across, float rise, Vector3 from) => maps.JoinedGroundNear(point, across, rise, from);
        public IReadOnlyList<Vector3> StandIns(Vector3 goal, float range, float rise, Vector3 from, Vector3 lean, int most) => only;
    }

    [Fact]
    public void AGoalWhoseGroundLiesLowerThanUsualIsReachedWithTheRequestsOwnRise()
    {
        // Like Foundation's crystal (its plaza about 5.8 out and 3.7 below it): here the plaza 3.7 below and about 5.7 out. With the
        // usual 3 yalms up or down it can't be reached; with Travel's own allowance for a main crystal (5) and its whole range (6) it is,
        // and the trip counts as there.
        var scene = new ZoneScene.Builder()
            .Floor(-60, -60, -5.2f, 60, 0).Floor(5.2f, -60, 60, 60, 0).Floor(-5.2f, -60, 5.2f, -5.2f, 0).Floor(-5.2f, 5.2f, 5.2f, 60, 0)
            .Block(new Vector3(-5.2f, 0, -5.2f), new Vector3(5.2f, 10, 5.2f))
            .Build();
        using var ground = Ground(scene);
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var crystal = new Vector3(0, 3.7f, 0);
        var usual = new TripRequest(new Vector3(-30, 0, 3), crystal, 6, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);
        Assert.NotNull(Plan(maps, usual).Failure);
        var plan = Plan(maps, usual with { Rise = 5 });
        Assert.Null(plan.Failure);
        var end = plan.Legs[^1].Points[^1];
        Assert.True(TripPlanner.GetsThere(end, crystal, 6, 5), $"the way ends at {end}");
        Assert.False(TripPlanner.GetsThere(end, crystal, 6), "the usual rise shouldn't take it");
        // The stand-in itself is ground to stand on: arriving there is judged with the usual rise, not the caller's 5.
        Assert.NotNull(plan.StandIn);
        Assert.Equal(TripPlanner.BesideRise, plan.EstimatedFor!.Rise);
        // The replay carries the allowance.
        Assert.Equal(5f, TripReplay.Read(TripReplay.Arguments(418, usual with { Rise = 5 }, TripVariation.ExactMode, null).Split(' ')).Request.Rise);
    }

    /// <summary>
    /// The lab's maps with one stand-in, whose walk ends beyond it outside the range (as a flight's landing may), and the map round that
    /// end still being built.
    /// </summary>
    private sealed class EndStillBuilding(LoadedTripMaps maps, Vector3 standIn, Vector3 end) : ITripMaps
    {
        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
        {
            if (from == end) return Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.NotReady, null));
            if (to == standIn) return Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, new GroundPath(PathEnd.Complete, [from, end], polygons: 2)));
            return maps.Walk(from, to, cancel);
        }
        public Task<NavStatus> FlightReady(CancellationToken cancel) => maps.FlightReady(cancel);
        public Vector3? Lift(Vector3 point, AirMode mode) => maps.Lift(point, mode);
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => maps.AirNear(point, mode, from);
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => maps.Fly(from, to, mode);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => maps.GroundUnder(point, depth);
        public bool? SmallIsland(Vector3 point) => maps.SmallIsland(point);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => maps.GroundTurnClear(from, to);
        public Vector3? JoinedGroundNear(Vector3 point, float across, float rise, Vector3 from) => maps.JoinedGroundNear(point, across, rise, from);
        public IReadOnlyList<Vector3> StandIns(Vector3 goal, float range, float rise, Vector3 from, Vector3 lean, int most) => [standIn];
    }

    [Fact]
    public void AWalkOnToTheStandInWhoseMapIsStillBeingBuiltAsksAgainShortly()
    {
        using var ground = Ground(Plaza());
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var standIn = new Vector3(-4.6f, 0.2f, 0);
        var plan = Plan(new EndStillBuilding(maps, standIn, new Vector3(-6, 0.2f, 0)), OnFoot(new Vector3(-30, 0, 3), 5));
        Assert.NotNull(plan.Failure);
        Assert.True(plan.Retryable);
        Assert.Contains("still being built", plan.Failure);
    }

    /// <summary>The lab's maps with one stand-in, the map round it still being built.</summary>
    private sealed class StandInStillBuilding(LoadedTripMaps maps, Vector3 standIn) : ITripMaps
    {
        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => to == standIn ? Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.NotReady, null)) : maps.Walk(from, to, cancel);
        public Task<NavStatus> FlightReady(CancellationToken cancel) => maps.FlightReady(cancel);
        public Vector3? Lift(Vector3 point, AirMode mode) => maps.Lift(point, mode);
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => maps.AirNear(point, mode, from);
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode) => maps.Fly(from, to, mode);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => maps.GroundUnder(point, depth);
        public bool? SmallIsland(Vector3 point) => maps.SmallIsland(point);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => maps.GroundTurnClear(from, to);
        public Vector3? JoinedGroundNear(Vector3 point, float across, float rise, Vector3 from) => maps.JoinedGroundNear(point, across, rise, from);
        public IReadOnlyList<Vector3> StandIns(Vector3 goal, float range, float rise, Vector3 from, Vector3 lean, int most) => [standIn];
    }

    [Fact]
    public void AStandInWhoseMapIsStillBeingBuiltAsksAgainShortly()
    {
        using var ground = Ground(Plaza());
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var plan = Plan(new StandInStillBuilding(maps, new Vector3(-4.6f, 0.2f, 0)), OnFoot(new Vector3(-30, 0, 3), 5));
        Assert.NotNull(plan.Failure);
        Assert.True(plan.Retryable);
        Assert.Contains("still being built", plan.Failure);
    }
}
