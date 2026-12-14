using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Climb;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;
using static Provenance.Tests.ClimbJumpTests;

namespace Provenance.Tests;

public class ClimbPlannerTests
{
    private static readonly ClimbBounds Everywhere = new(new Vector3(0, -1, 0), new Vector3(24, 20, 10));

    private static ClimbPlan Plan(Boxes boxes, Vector3 start, System.Func<Vector3, bool> goal, ClimbOptions? options = null) =>
        ClimbPlanner.Plan(boxes.Field, GroundSettings.Game, MovementModel.Measured, start, goal, Everywhere, options ?? new ClimbOptions());

    [Fact]
    public void Two_steps_too_tall_to_walk_are_climbed_with_jumps()
    {
        var boxes = new Boxes().Box(1, 0, 8, 10, 10).Box(8, 0, 12, 10, 11.2f).Box(12, 0, 20, 10, 12.4f);
        var plan = Plan(boxes, new Vector3(2, 10, 5), at => at.Y > 12.3f && at.X > 13);

        Assert.Equal(ClimbOutcome.Reached, plan.Outcome);
        Assert.Equal(2, plan.Legs.Count(l => l.Move == ClimbMove.Jump));
        Assert.True(plan.Legs[^1].To.Y > 12.3f);
    }

    [Fact]
    public void A_gap_is_crossed_with_one_jump_at_full_speed()
    {
        // A run, or forward held long enough before Jump to lift off at a run: the quicker one wins.
        var boxes = new Boxes().Box(1, 0, 8, 10, 10).Box(10, 0, 20, 10, 10);
        var plan = Plan(boxes, new Vector3(2, 10, 5), at => at.X > 12);

        Assert.Equal(ClimbOutcome.Reached, plan.Outcome);
        var jump = Assert.Single(plan.Legs, l => l.Move == ClimbMove.Jump);
        Assert.True(jump.Gait == JumpGait.Run || jump.Lead >= 0.12f, $"{jump.Gait} lead {jump.Lead}");
    }

    [Fact]
    public void Low_steps_are_walked_without_a_jump()
    {
        var boxes = new Boxes().Box(1, 0, 8, 10, 10).Box(8, 0, 12, 10, 10.4f).Box(12, 0, 20, 10, 10.8f);
        var plan = Plan(boxes, new Vector3(2, 10, 5), at => at.Y > 10.7f && at.X > 13);

        Assert.Equal(ClimbOutcome.Reached, plan.Outcome);
        Assert.All(plan.Legs, l => Assert.Equal(ClimbMove.Walk, l.Move));
    }

    [Fact]
    public void A_wall_taller_than_a_jump_is_unreachable()
    {
        var boxes = new Boxes().Box(1, 0, 8, 10, 10).Box(8, 0, 20, 10, 12.4f);
        var plan = Plan(boxes, new Vector3(2, 10, 5), at => at.Y > 12.3f);

        Assert.Equal(ClimbOutcome.Unreachable, plan.Outcome);
        Assert.Empty(plan.Legs);
    }

    [Fact]
    public void A_search_that_runs_out_of_room_says_so()
    {
        var boxes = new Boxes().Box(1, 0, 20, 10, 10);
        var plan = Plan(boxes, new Vector3(2, 10, 5), at => at.X > 18, new ClimbOptions { Budget = 10 });

        Assert.Equal(ClimbOutcome.OutOfBudget, plan.Outcome);
    }

    [Fact]
    public void A_start_off_the_ground_is_refused()
    {
        var boxes = new Boxes().Box(1, 0, 8, 10, 10);
        Assert.Equal(ClimbOutcome.NoStart, Plan(boxes, new Vector3(2, 15, 5), at => at.X > 6).Outcome);
    }

    [Fact]
    public void A_target_finds_the_same_climb_with_fewer_points()
    {
        var boxes = new Boxes().Box(1, 0, 14, 10, 10).Box(14, 0, 20, 10, 11.2f);
        bool Goal(Vector3 at) => at.Y > 11.1f && at.X > 16;
        var blind = Plan(boxes, new Vector3(2, 10, 5), Goal);
        var aimed = Plan(boxes, new Vector3(2, 10, 5), Goal, new ClimbOptions { Target = new Vector3(18, 11.2f, 5), TargetRadius = 2 });

        Assert.Equal(ClimbOutcome.Reached, aimed.Outcome);
        Assert.Equal(blind.Seconds, aimed.Seconds, 2);
        Assert.True(aimed.Nodes < blind.Nodes / 2, $"{aimed.Nodes} points against {blind.Nodes}");
    }

    [Fact]
    public void Proving_jumps_on_several_threads_finds_the_same_climb()
    {
        var boxes = new Boxes().Box(1, 0, 8, 10, 10).Box(8, 0, 12, 10, 11.2f).Box(12, 0, 20, 10, 12.4f);
        bool Goal(Vector3 at) => at.Y > 12.3f && at.X > 13;
        var one = Plan(boxes, new Vector3(2, 10, 5), Goal);
        var four = Plan(boxes, new Vector3(2, 10, 5), Goal, new ClimbOptions { Threads = 4 });

        Assert.Equal(ClimbOutcome.Reached, four.Outcome);
        Assert.Equal(one.Seconds, four.Seconds);
        Assert.Equal(one.Legs.Select(l => l.To), four.Legs.Select(l => l.To));
    }
}
