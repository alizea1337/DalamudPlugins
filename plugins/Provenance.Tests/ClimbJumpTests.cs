using System.Numerics;
using Provenance.Core.Logic.Nav.Climb;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Single jumps proved on solid boxes cut into a span grid, the same field the planner reads in game. The expected
/// distances come from the measured flights (run 3, 2026-12-14: lift-off to touchdown on the flat 0.681–0.688 s,
/// apex 1.80 y, run speed 6), not from the model.
/// </summary>
public class ClimbJumpTests
{
    internal const float Fast = 1f / 120, Slow = 1f / 18;
    private static readonly Vector3 East = Vector3.UnitX;

    /// <summary>A 24 by 10 yalm field with a pit floor at height 0 and boxes on it.</summary>
    internal sealed class Boxes
    {
        public readonly SpanGrid Grid = new();
        public Boxes()
        {
            Grid.Reset(120, 50, 0, 0, 0, 0.2f, 0.2f);
            Box(0, 0, 24, 10, 0);
        }

        /// <summary>A solid box from the pit floor up to <paramref name="top"/>, over x0..x1 and z0..z1 in yalms.</summary>
        public Boxes Box(float x0, float z0, float x1, float z1, float top)
        {
            var max = (int)System.MathF.Round(top / 0.2f);
            for (var x = (int)System.MathF.Round(x0 / 0.2f); x < (int)System.MathF.Round(x1 / 0.2f); x++)
                for (var z = (int)System.MathF.Round(z0 / 0.2f); z < (int)System.MathF.Round(z1 / 0.2f); z++)
                    Grid.Add(x, z, 0, max, GroundTileBuilder.AreaGround, 3);
            return this;
        }

        public JumpField Field => new(Grid, GroundSettings.Game, []);
    }

    private static JumpProof Run(Boxes boxes, float x, float y, float frame, JumpGait gait = JumpGait.Run) =>
        ClimbJump.Prove(boxes.Field, GroundSettings.Game, MovementModel.Measured, new Vector3(x, y, 5), East, gait, frame);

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
        // grindless's Bokairo climb: a standing jump against a 1.56 yalm face lands 0.57 yalms on from the start. Measured
        // at a high frame rate; what a long frame does to a standing jump's speed is not measured yet.
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Box(6, 0, 20, 10, 11.56f);
        var proof = Run(boxes, 5.6f, 10, Fast, JumpGait.Stand);

        Assert.Equal(JumpRefusal.None, proof.Refusal);
        Assert.Equal(11.56f, proof.Landing.Y, 1);
        Assert.InRange(proof.Landing.X - 5.6f, 0.57f - 0.35f, 0.57f + 0.35f);
    }

    [Fact]
    public void A_gap_wider_than_a_running_jump_is_refused()
    {
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Box(11, 0, 20, 10, 10);
        for (var x = 1.5f; x < 5.5f; x += 0.25f)
            Assert.NotEqual(JumpRefusal.None, Run(boxes, x, 10, Fast).Refusal);
    }

    [Fact]
    public void A_narrow_landing_holds_at_a_high_frame_rate_but_not_at_eighteen_frames_a_second()
    {
        // At 18 fps the Jump press goes on the frame nearest its point: up to a sixth of a yalm early or late at a run.
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Box(8.35f, 0, 8.95f, 10, 10);

        Assert.Equal(JumpRefusal.None, Run(boxes, 3.5f, 10, Fast).Refusal);
        Assert.NotEqual(JumpRefusal.None, Run(boxes, 3.5f, 10, Slow).Refusal);
    }

    [Fact]
    public void A_take_off_too_close_to_the_lip_for_a_late_press_is_refused()
    {
        // The run-up and the crouch carry the feet about a yalm; a late press at 18 fps a sixth more.
        var boxes = new Boxes().Box(1, 0, 6, 10, 10).Box(8, 0, 20, 10, 10);
        Assert.Equal(JumpRefusal.None, Run(boxes, 4.85f, 10, Fast).Refusal);
        Assert.Equal(JumpRefusal.TakeOff, Run(boxes, 4.85f, 10, Slow).Refusal);
    }
}
