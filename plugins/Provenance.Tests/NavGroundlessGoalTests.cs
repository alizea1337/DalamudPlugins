using System.Linq;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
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

    [Fact]
    public void AnExactStandingSpotOrARangeTheGroundDoesntReachStillFails()
    {
        using var ground = Ground(Plaza());
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        Assert.NotNull(Plan(maps, OnFoot(new Vector3(-30, 0, 3), 5) with { PreciseEnd = true }).Failure);
        Assert.NotNull(Plan(maps, OnFoot(new Vector3(-30, 0, 3), 3)).Failure);
    }

    [Fact]
    public void AGoalWithGroundUnderItIsPlannedAsBefore()
    {
        using var ground = Ground(Plaza());
        var maps = new LoadedTripMaps(ground, null, ZoneFixes.Empty);
        var beside = new Vector3(-10, 0, 0);
        var plan = TripPlanner.Plan(maps, OnFoot(new Vector3(-30, 0, 3), 5) with { To = beside }, CancellationToken.None, variation: TripVariation.ExactMode)
            .GetAwaiter().GetResult();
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
}
