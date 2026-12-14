using System;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public sealed class MoveTestTests
{
    private static MoveFrame Ground(double t, float y = 0, float x = 0) => new(t, new Vector3(x, y, 0), false);
    private static MoveFrame Air(double t, float y) => new(t, new Vector3(0, y, 0), true);

    [Fact]
    public void A_step_waits_its_delay_after_the_start_then_holds()
    {
        var run = new MoveTestRun(new MoveTest("accel", "", [new(MoveCue.Start, 0.3f, Move: true), new(MoveCue.Start, 1f, Move: false)]), 0f);
        Assert.False(run.Next(Ground(0)).Move);
        Assert.False(run.Next(Ground(0.29)).Move);
        Assert.True(run.Next(Ground(0.31)).Move);
        // The second step counts from the first one firing.
        Assert.True(run.Next(Ground(1.2)).Move);
        Assert.False(run.Next(Ground(1.32)).Move);
    }

    [Fact]
    public void Jump_is_pressed_on_one_frame_only()
    {
        var run = new MoveTestRun(new MoveTest("hop", "", [new(MoveCue.Start, 0.2f, Jump: true)]), 0f);
        Assert.False(run.Next(Ground(0)).Jump);
        Assert.False(run.Next(Ground(0.1)).Jump);
        Assert.True(run.Next(Ground(0.21)).Jump);
        Assert.False(run.Next(Ground(0.24)).Jump);
    }

    [Fact]
    public void The_apex_comes_after_lift_off_never_in_the_crouch()
    {
        // The airborne flag is on through the crouch, and the floor's height wobbles there: no apex before the feet leave.
        var run = new MoveTestRun(new MoveTest("release", "",
            [new(MoveCue.Start, 0f, Move: true), new(MoveCue.Start, 0.1f, Jump: true), new(MoveCue.Apex, 0f, Move: false)]), 0f);
        run.Next(Ground(0, 4f));
        Assert.True(run.Next(Ground(0.11, 4f)).Jump);
        Assert.True(run.Next(Air(0.13, 4f)).Move);
        Assert.True(run.Next(Air(0.15, 3.99f)).Move);
        Assert.True(run.Next(Air(0.2, 4.5f)).Move);
        Assert.True(run.Next(Air(0.25, 5.8f)).Move);
        Assert.False(run.Next(Air(0.3, 5.7f)).Move);
    }

    [Fact]
    public void Lift_off_is_the_first_frame_risen_above_the_crouch()
    {
        var run = new MoveTestRun(new MoveTest("side", "",
            [new(MoveCue.Start, 0f, Move: true), new(MoveCue.Start, 0.1f, Jump: true), new(MoveCue.LiftOff, 0f, Turn: 90f)]), 0f);
        run.Next(Ground(0, 4f));
        run.Next(Ground(0.11, 4f));
        Assert.Equal(0f, run.Next(Air(0.13, 4f)).Heading, 3);
        Assert.Equal(0f, run.Next(Air(0.17, 4.01f)).Heading, 3);
        Assert.Equal(MathF.PI / 2, run.Next(Air(0.2, 4.1f)).Heading, 3);
    }

    [Fact]
    public void A_turn_is_relative_to_the_heading_at_the_start()
    {
        var run = new MoveTestRun(new MoveTest("turn", "", [new(MoveCue.Start, 0f, Move: true), new(MoveCue.Start, 0.5f, Turn: 90f)]), 1f);
        Assert.Equal(1f, run.Next(Ground(0)).Heading, 3);
        Assert.Equal(1f + MathF.PI / 2, run.Next(Ground(0.6)).Heading, 3);
    }

    [Fact]
    public void It_ends_once_landed_and_still_after_the_last_step()
    {
        var run = new MoveTestRun(new MoveTest("hop", "", [new(MoveCue.Start, 0f, Jump: true)]), 0f);
        run.Next(Ground(0));
        run.Next(Air(0.1, 0.5f));
        Assert.False(run.Next(Ground(0.5)).Done);
        Assert.False(run.Next(Ground(0.9)).Done);
        Assert.True(run.Next(Ground(1.05)).Done);
    }

    [Fact]
    public void It_ends_at_its_time_limit_whatever_happens()
    {
        var run = new MoveTestRun(new MoveTest("stuck", "", [new(MoveCue.Landed, 0f, Move: false)]), 0f);
        Assert.False(run.Next(Ground(0)).Done);
        Assert.True(run.Next(Ground(MoveTestRun.Limit + 0.1)).Done);
    }

    [Fact]
    public void Every_named_test_has_steps_and_a_unique_name()
    {
        Assert.NotEmpty(MoveTests.All);
        Assert.Equal(MoveTests.All.Length, MoveTests.All.DistinctBy(t => t.Name).Count());
        Assert.All(MoveTests.All, t => Assert.NotEmpty(t.Steps));
    }
}
