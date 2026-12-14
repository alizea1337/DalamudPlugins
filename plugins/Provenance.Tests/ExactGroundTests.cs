using System;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Climb;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The climb's ground made from a zone scene: what the game collides with reaches it, the invisible colliders
/// (layout collision boxes, and the live boxes and planes read in game) as much as the visible parts.
/// </summary>
public class ExactGroundTests
{
    private static ExactGround Ground(ZoneScene scene)
    {
        var settings = GroundSettings.Game;
        return new GroundTileBuilder(settings).Exact(scene, settings.TileOf(5, 5))!;
    }

    /// <summary>A floor, and an invisible collider 4 high standing across the way east at x 6.</summary>
    private static ZoneScene WithWall(ColliderMesh shape, Matrix4x4 place)
    {
        var builder = new ZoneScene.Builder().Floor(-40, -40, 60, 60, 0);
        return builder.Place(builder.Mesh(shape), place, origin: ColliderOrigin.Invisible).Build();
    }

    public static TheoryData<string> Walls => new() { "box", "two-sided plane" };

    private static ZoneScene Wall(string kind) => kind == "box"
        ? WithWall(UnitShapes.Box, Matrix4x4.CreateScale(0.2f, 2, 3) * Matrix4x4.CreateTranslation(6, 2, 5))
        // The unit plane stands in X and Y; turned a quarter about Y it stands across the way east.
        : WithWall(UnitShapes.PlaneTwoSided, Matrix4x4.CreateScale(3, 2, 1) * Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateTranslation(6, 2, 5));

    [Theory]
    [MemberData(nameof(Walls))]
    public void An_invisible_collider_keeps_the_body_off_it(string kind)
    {
        var ground = Ground(Wall(kind));

        Assert.True(ground.Clear(new Vector3(3, 0, 5), 0, 0));
        Assert.False(ground.Clear(new Vector3(5.7f, 0, 5), 0, 0));
    }

    [Theory]
    [MemberData(nameof(Walls))]
    public void A_jump_does_not_pass_through_an_invisible_collider(string kind)
    {
        var proof = ClimbJump.Prove(Ground(Wall(kind)), GroundSettings.Game, MovementModel.Measured, new Vector3(3.5f, 0, 5), Vector3.UnitX,
            JumpGait.Run, 1f / 60);

        Assert.True(proof.Refusal != JumpRefusal.None || proof.Landing.X < 6, $"{proof.Refusal} at {proof.Landing}");
    }
}
