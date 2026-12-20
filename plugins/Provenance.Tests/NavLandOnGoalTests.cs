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
/// A spot on a narrow plank off a tower, under an overhang, high over the ground (Loth ast Gnath): the flight map has no free air
/// over it, so a flight ends beside it. A trip asked to land on its goal (a vista) comes down on the goal itself from there; any
/// other trip plans as before.
/// </summary>
public class NavLandOnGoalTests
{
    private static readonly Vector3 Plank = new(7, 20, 0);

    private static ZoneScene TowerWithPlank() => new ZoneScene.Builder()
        .Floor(-60, -60, 60, 60, 0)
        .Block(new Vector3(-6, 0, -4), new Vector3(6, 30, 4))
        .Floor(6, -1.5f, 8, 1.5f, 20)
        .Block(new Vector3(-6, 23, -4), new Vector3(7.5f, 30, 4))
        .Build();

    private static GroundMap Ground(ZoneScene scene)
    {
        var settings = GroundSettings.Game;
        var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        return ground;
    }

    /// <summary>The plank shut in by a great block round it: open air is only far off, beyond 4 yalms across and 12 above.</summary>
    private static ZoneScene PlankShutIn() => new ZoneScene.Builder()
        .Floor(-60, -60, 60, 60, 0)
        .Block(new Vector3(-6, 0, -4), new Vector3(6, 30, 4))
        .Floor(6, -1.5f, 8, 1.5f, 20)
        .Block(new Vector3(0, 21, -8), new Vector3(16, 40, 8))
        .Build();

    private static TripPlan Plan(bool landOnGoal, ZoneScene? shape = null)
    {
        var scene = shape ?? TowerWithPlank();
        using var ground = Ground(scene);
        var maps = new LoadedTripMaps(ground, AirMapBuilder.Build(scene), ZoneFixes.Empty);
        var r = new TripRequest(new Vector3(40, 0, 40), Plank, 5, MayFly: true, MayMount: true, Mounted: true, Flying: false, Diving: false)
            { LandOnGoal = landOnGoal };
        return TripPlanner.Plan(maps, r, CancellationToken.None, variation: TripVariation.ExactMode).GetAwaiter().GetResult();
    }

    [Fact]
    public void AVistaOnAPlankWithNoFreeAirOverItIsLandedOnFromBeside()
    {
        var plan = Plan(landOnGoal: true);
        Assert.Null(plan.Failure);
        var last = plan.Legs[^1];
        Assert.True(last is { Kind: LegKind.Fly, Land: true }, $"the last leg is {last.Kind}, landing {last.Land}");
        Assert.Equal(Plank + new Vector3(0, TripPlanner.Hover, 0), last.Points[^1]);
    }

    [Fact]
    public void WithNoOpenAirCloseEnoughOverThePlankTheLandingOnItFailsRatherThanLandingBeside()
    {
        var plan = Plan(landOnGoal: true, PlankShutIn());
        Assert.True(plan.Failure != null, string.Join(" | ", plan.Legs.Select(l => $"{l.Kind} land {l.Land} end {l.Points[^1]}")));
        Assert.DoesNotContain(plan.Legs, l => l is { Kind: LegKind.Fly, Land: true });
    }

    [Fact]
    public async Task ALandingOnAGoalAShortWalkAwayStillFliesRatherThanWalking()
    {
        // A spot whose ground the character could walk to (a CantStand on the ground map): the second try is still a landing on it.
        var scene = TowerWithPlank();
        using var ground = Ground(scene);
        var maps = new LoadedTripMaps(ground, AirMapBuilder.Build(scene), ZoneFixes.Empty);
        var spot = new Vector3(30, 0, 30);
        var r = new TripRequest(new Vector3(36, 0, 36), spot, 1, MayFly: true, MayMount: true, Mounted: true, Flying: false, Diving: false)
            { LandOnGoal = true };
        var plan = await TripPlanner.Plan(maps, r, CancellationToken.None, variation: TripVariation.ExactMode);
        Assert.Null(plan.Failure);
        Assert.True(plan.Legs[^1] is { Kind: LegKind.Fly, Land: true }, string.Join(" | ", plan.Legs.Select(l => $"{l.Kind} land {l.Land}")));
        Assert.Equal(spot + new Vector3(0, TripPlanner.Hover, 0), plan.Legs[^1].Points[^1]);
    }

    [Fact]
    public void AnyOtherTripToThePlankPlansAsBefore()
    {
        var plan = Plan(landOnGoal: false);
        Assert.DoesNotContain(plan.Legs, l => l is { Kind: LegKind.Fly, Land: true } && l.Points[^1] == Plank + new Vector3(0, TripPlanner.Hover, 0));
    }
}
