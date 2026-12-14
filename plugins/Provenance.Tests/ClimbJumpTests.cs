using System.Numerics;
using Provenance.Core.Logic.Nav.Climb;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Single jumps proved on solid boxes made of triangles, the exact ground the planner reads in game. The expected
/// distances come from the measured flights (run 3, 2026-12-14: lift-off to touchdown on the flat 0.681–0.688 s,
/// apex 1.80 y, run speed 6), not from the model.
/// </summary>
public class ClimbJumpTests
{
    internal const float Fast = 1f / 120, Slow = 1f / 18;
    private static readonly Vector3 East = Vector3.UnitX;

    /// <summary>A 24 by 10 yalm ground with a pit floor at height 0 and solid boxes on it, as triangles.</summary>
    internal sealed class Boxes
    {
        private readonly System.Collections.Generic.List<float> verts = [];
        private readonly System.Collections.Generic.List<int> areas = [];

        public Boxes() => Box(-2, -2, 26, 12, 0);

        private void Triangle(Vector3 a, Vector3 b, Vector3 c, int area)
        {
            verts.AddRange([a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z]);
            areas.Add(area);
        }

        /// <summary>A solid box from below the pit floor up to <paramref name="top"/>, over x0..x1 and z0..z1 in yalms.</summary>
        public Boxes Box(float x0, float z0, float x1, float z1, float top)
        {
            const int wall = 0;
            float bottom = -1;
            Vector3 P(float x, float y, float z) => new(x, y, z);
            // The top faces up: counter-clockwise seen from above.
            Triangle(P(x0, top, z0), P(x0, top, z1), P(x1, top, z1), GroundTileBuilder.AreaGround);
            Triangle(P(x0, top, z0), P(x1, top, z1), P(x1, top, z0), GroundTileBuilder.AreaGround);
            foreach (var (a, b) in new[] { (P(x0, 0, z0), P(x1, 0, z0)), (P(x1, 0, z0), P(x1, 0, z1)), (P(x1, 0, z1), P(x0, 0, z1)), (P(x0, 0, z1), P(x0, 0, z0)) })
            {
                Triangle(a with { Y = bottom }, b with { Y = bottom }, b with { Y = top }, wall);
                Triangle(a with { Y = bottom }, b with { Y = top }, a with { Y = top }, wall);
            }
            return this;
        }

        /// <summary>A walkable sheet with no sides, rising from <paramref name="y0"/> at x0 to <paramref name="y1"/> at x1.</summary>
        public Boxes Ramp(float x0, float z0, float x1, float z1, float y0, float y1)
        {
            Triangle(new(x0, y0, z0), new(x0, y0, z1), new(x1, y1, z1), GroundTileBuilder.AreaGround);
            Triangle(new(x0, y0, z0), new(x1, y1, z1), new(x1, y1, z0), GroundTileBuilder.AreaGround);
            return this;
        }

        public ExactGround Field => new([.. verts], [.. areas], -2, -2, 26, 12, [], GroundSettings.Game.AgentHeight);
    }

    private static JumpProof Run(Boxes boxes, float x, float y, float frame, JumpGait gait = JumpGait.Run, float lead = 0) =>
        ClimbJump.Prove(boxes.Field, GroundSettings.Game, MovementModel.Measured, new Vector3(x, y, 5), East, gait, frame, lead);

    [Fact]
    public void A_running_jump_on_the_flat_lands_as_far_as_the_measured_flight_carries()
    {
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Box(8, 0, 20, 10, 10);
        var proof = Run(boxes, 3.5f, 10, Fast);

        Assert.Equal(JumpRefusal.None, proof.Refusal);
        Assert.InRange(proof.Landing.X - proof.LiftOff.X, 6 * 0.681f - 0.1f, 6 * 0.688f + 0.1f);
        Assert.Equal(10, proof.Landing.Y, 1);
    }

    [Fact]
    public void A_ledge_one_point_two_up_is_jumped_onto()
    {
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Box(6, 0, 20, 10, 11.2f);
        var proof = Run(boxes, 3.5f, 10, Fast);

        Assert.Equal(JumpRefusal.None, proof.Refusal);
        Assert.Equal(11.2f, proof.Landing.Y, 1);
        Assert.True(proof.Landing.X > 6.4f);
    }

    [Fact]
    public void A_ledge_above_the_top_of_the_jump_is_not_reached()
    {
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Box(6, 0, 20, 10, 12f);
        for (var x = 1.5f; x < 5.6f; x += 0.25f)
            foreach (var gait in new[] { JumpGait.Run, JumpGait.Walk, JumpGait.Stand })
                if (Run(boxes, x, 10, Fast, gait) is { Refusal: JumpRefusal.None } proof)
                    Assert.True(proof.Landing.Y < 11, $"landed on the ledge from {x} at a {gait}");
    }

    [Fact]
    public void A_standing_jump_against_a_face_slides_up_it_and_lands_on_top()
    {
        // Pressed against the face (the body's half a yalm from it), Jump and forward together: the body slides up the face
        // and goes on over the lip once the rounded bottom clears it. grindless's Bokairo climb has this hop onto a 1.56
        // yalm face landing 0.57 yalms on (a scripted route, so only roughly).
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Box(6, 0, 20, 10, 11.56f);
        var start = 6 - ExactGround.Radius - 0.01f;
        var proof = Run(boxes, start, 10, Fast, JumpGait.Stand);

        Assert.Equal(JumpRefusal.None, proof.Refusal);
        Assert.Equal(11.56f, proof.Landing.Y, 2);
        Assert.InRange(proof.Landing.X - start, 0.57f - 0.25f, 0.57f + 0.25f);
    }

    [Fact]
    public void A_ledge_just_under_the_top_of_the_jump_is_reached_on_exact_heights()
    {
        // 1.75 yalms against an apex of 1.80: a floor rounded up to a 0.2 yalm cell would read 1.8 and miss it.
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Box(6, 0, 20, 10, 11.75f);
        var held = false;
        for (var x = 1.5f; x < 5.5f && !held; x += 0.05f)
            foreach (var gait in new[] { JumpGait.Run, JumpGait.Walk, JumpGait.Stand })
                held |= Run(boxes, x, 10, Fast, gait) is { Refusal: JumpRefusal.None, Landing.Y: > 11.7f };
        Assert.True(held);
    }

    [Fact]
    public void A_gap_wider_than_a_running_jump_is_refused()
    {
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Box(11, 0, 20, 10, 10);
        for (var x = 1.5f; x < 5.5f; x += 0.25f)
            Assert.NotEqual(JumpRefusal.None, Run(boxes, x, 10, Fast).Refusal);
    }

    [Fact]
    public void A_landing_at_a_board_edge_holds_at_a_high_frame_rate_but_not_at_eighteen_frames_a_second()
    {
        // At 18 fps the Jump press goes on the frame nearest its point: up to a sixth of a yalm early or late at a run. The
        // touchdown lies just past the board's far edge, where the rounded bottom still holds; a late press at 18 fps carries
        // it past the edge into the pit.
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Box(7, 0, 8.46f, 10, 10);

        Assert.Equal(JumpRefusal.None, Run(boxes, 3.5f, 10, Fast).Refusal);
        Assert.NotEqual(JumpRefusal.None, Run(boxes, 3.5f, 10, Slow).Refusal);
    }

    [Fact]
    public void A_take_off_too_close_to_the_lip_for_a_late_press_is_refused()
    {
        // The run-up and the crouch carry the feet about a yalm; a late press at 18 fps a sixth more. The rounded bottom holds
        // on to the lip until the middle is about 0.41 past it (the slope limit).
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Box(8, 0, 20, 10, 10);
        Assert.Equal(JumpRefusal.None, Run(boxes, 5.3f, 10, Fast).Refusal);
        Assert.Equal(JumpRefusal.TakeOff, Run(boxes, 5.3f, 10, Slow).Refusal);
    }

    [Fact]
    public void Forward_held_a_moment_before_jump_carries_further_off_a_short_board_than_a_standing_jump()
    {
        // A board 1.2 deep: no room for a run-up, but forward held 0.08 s before Jump lifts off at about 5 yalms a second.
        var boxes = new Boxes().Box(0, 0, 1.2f, 10, 10).Box(3.3f, 0, 20, 10, 10);
        var standing = Run(boxes, 0.6f, 10, Fast, JumpGait.Stand);
        var led = Run(boxes, 0.6f, 10, Fast, JumpGait.Stand, lead: 0.08f);

        Assert.NotEqual(JumpRefusal.None, standing.Refusal);
        Assert.Equal(JumpRefusal.None, led.Refusal);
        Assert.Equal(10, led.Landing.Y, 1);
        Assert.InRange(led.Landing.X, 3.3f, 5.5f);
    }

    [Fact]
    public void Falling_feet_that_meet_a_slope_rising_ahead_step_onto_it()
    {
        // The flight crosses a 27 degree ramp just under its surface near the top of the jump: the body steps onto the slope (grindless Shiokaze leg 8).
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Ramp(6.2f, 0, 12, 10, 11.6f, 14.5f);
        var proof = Run(boxes, 3.5f, 10, Fast);

        Assert.Equal(JumpRefusal.None, proof.Refusal);
        Assert.InRange(proof.Landing.Y, 11.6f, 12.4f);
    }
}
