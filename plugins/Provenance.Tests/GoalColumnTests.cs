using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

public class GoalColumnTests
{
    private const ulong DiveWater = Surfaces.Water | Surfaces.Switched;
    private const ulong Lid = Surfaces.Switched | 0x7001;
    private static readonly Vector3 Goal = new(30, -39.7f, 30);

    /// <summary>A lake 40 yalms deep; with the lid, a collider the game has switched on lies across it and stands out of the water.</summary>
    private static (AirMap Map, List<LayoutPiece> Pieces) Lake(bool lid)
    {
        var pieces = new List<LayoutPiece>
        {
            new(PieceShape.Box, "", Matrix4x4.CreateScale(2) * Matrix4x4.CreateTranslation(5, 0, 5), 0x7001, ulong.MaxValue, ColliderOrigin.Invisible, 0x77),
        };
        var world = new ZoneScene.Builder().Floor(0, 0, 60, 60, -40).Floor(0, 0, 60, 60, 0, DiveWater);
        if (lid)
        {
            var piece = new LayoutPiece(PieceShape.Box, "", Matrix4x4.CreateScale(30, 1, 30) * Matrix4x4.CreateTranslation(30, 0, 30),
                Lid, ulong.MaxValue, ColliderOrigin.Invisible, 0xABC);
            pieces.Add(piece);
            world.Place(world.Mesh(UnitShapes.Box), piece.World, piece.Key, piece.MaterialId, piece.MaterialMask, piece.Origin);
        }
        return (AirMapBuilder.Build(world.Build()), pieces);
    }

    [Fact]
    public void It_names_the_water_over_a_goal_on_a_lake_bed()
    {
        var (map, pieces) = Lake(lid: false);
        var text = GoalColumn.Describe(map, pieces, Goal);
        Assert.Contains("over the goal (30.0 -39.7 30.0)", text);
        Assert.Contains("water -38.", text);
        Assert.Contains("simple shapes: none", text);
    }

    [Fact]
    public void It_names_a_switched_collider_that_takes_the_water_away()
    {
        var (map, pieces) = Lake(lid: true);
        var text = GoalColumn.Describe(map, pieces, Goal);
        Assert.DoesNotContain("water", text);
        Assert.Contains("Invisible Box ABC -1.0 to 1.0 material 7401", text);
        Assert.DoesNotContain(" 77 ", text);
    }

    [Fact]
    public void Without_a_flight_map_or_off_it_it_says_so()
    {
        Assert.Contains("no flight map", GoalColumn.Describe(null, [], Goal));
        Assert.Contains("off the flight map", GoalColumn.Describe(Lake(lid: false).Map, [], new Vector3(5000, 0, 5000)));
    }
}
