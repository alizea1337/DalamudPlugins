using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class NavLedgeTripTests
{
    [Fact]
    public void AnOldRoutePublishedMidJumpCannotInterruptTheLanding()
    {
        var trip = Started(Jump);
        trip.Tick(Feet(0, RunUp));
        Assert.Equal(TripPress.Jump, trip.Tick(Feet(.24, Jump.From)).Press);
        var air = new Vector3(0, 1.8f, 2);
        trip.Tick(Feet(.66, air, 4));
        var latest = trip.Request with { To = Jump.To + 12 * Vector3.UnitX };
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [RunUp, Jump.To])], false, "", null), .67);
        trip.FollowPreviousRoute(latest);
        trip.QueueQuery();
        trip.Tick(Feet(.7, air, 4));
        Assert.Equal(TripPhase.Crossing, trip.Phase);
        Assert.True(trip.NeedsFooting);
        trip.Tick(Feet(.9, Jump.To, 5));
        trip.Tick(Feet(1.07, Jump.To));
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(latest.To, trip.Request.To);
    }

    [Fact]
    public void ANewGoalOnlyHoldsTheWalkWithinFiveYalmsOfTheDrop()
    {
        var edge = 10 * Vector3.UnitZ;
        var below = new Vector3(0, -2, 11.5f);
        var goal = new Vector3(0, -2, 20);
        var trip = new Trip(new TripRequest(Vector3.Zero, goal, 1, false, true, false, false, false), 7, null);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, edge, below, goal], Drop: 1)], false, "", null), 0);
        Assert.True(trip.Retarget(goal + 4 * Vector3.UnitX, 1));
        trip.ReleaseQuery(0);
        for (var i = 0; i < 10; i++)
            Assert.True(trip.Tick(Feet(i / 12d, i * .5f * Vector3.UnitZ)).Move);
        Assert.False(trip.Tick(Feet(10 / 12d, 5 * Vector3.UnitZ)).Move);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FinishingAWalkOffLegBeforeTheFallFlagClearsAllowsRetargets(bool duringFall)
    {
        var edge = 10 * Vector3.UnitZ;
        var below = new Vector3(0, -2, 11.5f);
        var goal = new Vector3(0, -2, 20);
        var driver = new TripDriver();
        var request = new TripRequest(Vector3.Zero, goal, 1, false, true, false, false, false);
        driver.Go(request, 133, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, edge, below], Drop: 1),
            new TripLeg(LegKind.Walk, [below, goal])], false, "", null), 0);
        var trip = driver.Trip!;
        for (var i = 0; i <= 20; i++) trip.Tick(Feet(i / 12d, i * .5f * Vector3.UnitZ));
        trip.Tick(Feet(1.75, new Vector3(0, -.5f, 10.5f), 4));
        Assert.True(trip.TransferUnderWay);
        var latest = request with { From = below, To = goal + 4 * Vector3.UnitX };
        if (duringFall) Assert.Null(driver.Go(latest, 133, 1.8).Plan);
        trip.Tick(Feet(1.9, below, 4));
        if (duringFall)
        {
            Assert.True(trip.NeedsFooting);
            Assert.Null(driver.Tick(new NavWorld(Feet(1.95, below, 4), 133)).Plan);
            var plan = driver.Tick(new NavWorld(Feet(2, below), 133)).Plan;
            Assert.Equal(latest.To, plan?.To);
            Assert.Equal(below, plan?.From);
            return;
        }
        trip.Tick(Feet(2, below));
        Assert.False(trip.TransferUnderWay);
        Assert.NotNull(driver.Go(latest, 133, 2.1).Plan);
    }

    private static readonly GroundLink Jump = new(Vector3.Zero, new(0, 0, 4), LinkKind.Jump, false, 37);
    private static readonly Vector3 RunUp = new(0, 0, -1.5f);

    private static Trip Started(GroundLink link)
    {
        var request = new TripRequest(RunUp, link.To, 1, false, true, false, false, false);
        var trip = new Trip(request, 7, null);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Crossing, [link.From, link.To], Crossing: link)], false, "", null), 0);
        return trip;
    }

    private static TripSense Feet(double t, Vector3 at, byte state = 0)
        => new(t, at, 0, false, false, false, state != 0, MoveState: state);

    /// <summary>The frames between two moments (30 a second, neither end included), moving evenly from one point to the other.</summary>
    private static void Glide(Trip trip, double from, double to, Vector3 a, Vector3 b, byte state)
    {
        for (var t = from + 1 / 30.0; t < to - 1e-9; t += 1 / 30.0)
            trip.Tick(Feet(t, Vector3.Lerp(a, b, (float)((t - from) / (to - from))), state));
    }

    [Fact]
    public void Replanning_on_touchdown_uses_one_of_three_map_changes()
    {
        var trip = Started(Jump);
        trip.Tick(Feet(0, RunUp));
        trip.Tick(Feet(0.24, Vector3.Zero));
        trip.Tick(Feet(0.5, Vector3.UnitY, 4));
        trip.MapChanged(0.6);
        trip.MapChanged(0.7);
        trip.Tick(Feet(1, Jump.To));
        var goal = Jump.To + Vector3.UnitZ * 40;
        var plan = new TripPlan([new TripLeg(LegKind.Walk, [Jump.To, goal])], false, "", null);
        for (var t = 2; t <= 4; t++)
        {
            Assert.True(trip.Tick(Feet(t, Jump.To)).Replan);
            trip.Planned(plan, t);
            trip.MapChanged(t + 0.25);
        }
        Assert.Equal(TripPhase.Failed, trip.Phase);
    }

    [Fact]
    public void Running_jump_is_pressed_once_at_the_checked_point_and_ends_only_on_ground()
    {
        var trip = Started(Jump);
        Assert.Equal(TripPress.None, trip.Tick(Feet(0, RunUp)).Press);
        Assert.Equal(TripPress.None, trip.Tick(Feet(0.15, new(0, 0, -0.55f))).Press);
        var press = trip.Tick(Feet(0.24, Vector3.Zero));
        Assert.True(press.Move);
        Assert.Equal(TripPress.Jump, press.Press);
        Assert.Equal(TripPress.None, trip.Tick(Feet(0.31, new(0, 0, 0.42f), 1)).Press);
        // In the air frame by frame (frames further apart would read as a stall and spoil the sample).
        Glide(trip, 0.31, 0.64, new(0, 0, 0.42f), new(0, 1.8f, 2.4f), 4);
        Assert.Equal(TripPress.None, trip.Tick(Feet(0.64, new(0, 1.8f, 2.4f), 4)).Press);
        Glide(trip, 0.64, 1, new(0, 1.8f, 2.4f), Jump.To, 4);
        trip.Tick(Feet(1, Jump.To, 5));
        Assert.False(trip.Over);
        trip.Tick(Feet(1.07, Jump.To));
        Assert.Equal(TripPhase.Done, trip.Phase);
        // In the air from the press to the feet's first still frame on the far side.
        Assert.Equal(new MeasureSample(MoveMeasure.Jump, (float)(1.07 - 0.24)), Assert.Single(trip.Samples));
    }

    [Fact]
    public void Drop_walks_off_once_and_a_wrong_floor_is_rejected_and_recorded_before_replanning()
    {
        var link = new GroundLink(Vector3.Zero, new(0, -2, 2), LinkKind.Drop, false, 83);
        var store = new LearnedStuck();
        var driver = new TripDriver(learning: new TripLearning(store, () => 100));
        var request = new TripRequest(RunUp, link.To, 1, false, true, false, false, false);
        driver.Go(request, 340, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Crossing, [link.From, link.To], Crossing: link)], false, "", null), 0);
        DriverOrder Step(double t, Vector3 at, byte state = 0, bool injected = true)
            => driver.Tick(new NavWorld(Feet(t, at, state), 340, InjectedLastFrame: injected));

        Assert.True(Step(0, RunUp, injected: false).Move);
        Assert.Equal(TripPress.None, Step(0.23, Vector3.Zero).Press);
        Assert.Equal(TripPress.None, Step(0.43, new(0, -0.1f, 1), 2).Press);
        Assert.Null(Step(0.73, new(0, -2, 2), 4).Rejected);
        var wrongFloor = new Vector3(0, -3, 2);
        var landed = Step(0.81, wrongFloor, injected: false);
        Assert.Equal(link, landed.Rejected);
        Assert.False(landed.Move);
        var spot = Assert.Single(store.For(340, 100));
        Assert.Equal((link.Id, StuckAttempt.Drop, link.From), (spot.Link, spot.Tried, spot.Position));
        var replan = Step(0.85, wrongFloor, injected: false);
        Assert.Equal(wrongFloor, replan.Plan?.From);
        Assert.Null(replan.Rejected);
        Assert.Null(Step(0.9, wrongFloor).Plan);
        Assert.Equal(1, Assert.Single(store.For(340, 100)).Count);
        // Down on the wrong floor: the drop's time in the air is no sample.
        Assert.Empty(driver.Trip!.Samples);
    }

    [Theory]
    [InlineData(6, 30, 0.14f, false)]
    [InlineData(6, 60, -0.12f, true)]
    [InlineData(12, 30, 0.06f, false)]
    [InlineData(12, 30, -0.16f, true)]
    [InlineData(12, 60, -0.14f, true)]
    public void Grounded_frames_at_walking_or_riding_speed_press_before_the_lip(float speed, int fps, float offset, bool uneven)
    {
        var mounted = speed > 6;
        var link = mounted ? Jump with { Id = 0x20000034u } : Jump;
        var trip = Started(link);
        var pressOffset = mounted ? 0.42f : 0;
        var at = RunUp + Vector3.UnitZ * (offset - pressOffset);
        double time = 0;
        for (var frame = 0; frame < fps; frame++)
        {
            var order = trip.Tick(Feet(time, at) with { Mounted = speed > 6 });
            Assert.Null(order.Rejected);
            if (order.Press == TripPress.Jump)
            {
                // A coarse frame can straddle the 0.2-y window. Choose the closest safe input tick.
                Assert.InRange(at.Z + pressOffset, mounted ? -0.31f : -0.19f, 0.105f);
                return;
            }
            var dt = (uneven && frame % 4 == 3 ? 1.25f : 1f) / fps;
            if (order.Move) at += Heading.Direction(order.Heading) * (dt * speed);
            time += dt;
            Assert.True(at.Z < 0.7f, "Walked over the lip without jumping.");
        }
        Assert.Fail("No jump within the run-up.");
    }

    [Fact]
    public void A_fall_that_outlasts_the_crossing_never_starts_a_ground_replan_in_midair()
    {
        var trip = Started(Jump);
        trip.Tick(Feet(0, RunUp));
        trip.Tick(Feet(0.24, Vector3.Zero));
        var falling = new Vector3(0, -1, 4);
        trip.Tick(Feet(0.77, falling, 4));
        Assert.True(trip.Landing);
        Assert.Equal(Jump, trip.Tick(Feet(8.05, falling, 4)).Rejected);
        Assert.True(trip.NeedsFooting);
        Assert.False(trip.Tick(Feet(8.1, falling, 4)).Replan);
        Assert.True(trip.Tick(Feet(8.3, falling - Vector3.UnitY)).Replan);

        var lost = Started(Jump);
        lost.Tick(Feet(0, RunUp));
        lost.Tick(Feet(0.24, Vector3.Zero));
        lost.Tick(Feet(8.1, falling, 4));
        Assert.False(lost.Tick(Feet(20, falling, 4)).Replan);
        Assert.Equal(TripPhase.Failed, lost.Phase);
    }

    [Fact]
    public void A_slow_dismount_leaves_the_time_to_line_up_for_the_jump()
    {
        var trip = Started(Jump);
        var at = RunUp + 3 * Vector3.UnitX;
        TripOrder Step(double t, bool mounted)
        {
            var order = trip.Tick(new TripSense(t, at, 0, mounted, false, false, false));
            Assert.Null(order.Rejected);
            return order;
        }
        // The first press is lost, the second one takes: off the mount after 5.8 seconds, three yalms beside the run-up.
        for (var t = 0.0; t <= 5.8; t += 1 / 30.0) Step(t, mounted: true);
        var press = TripPress.None;
        for (var t = 5.8 + 1 / 30.0; t < 12 && press != TripPress.Jump; t += 1 / 30.0)
        {
            var order = Step(t, mounted: false);
            press = order.Press;
            // Two seconds more until the character moves as it is told.
            if (order.Move && t >= 7.8) at += Heading.Direction(order.Heading) * 0.2f;
        }
        Assert.Equal(TripPress.Jump, press);
    }

    [Fact]
    public void A_mount_that_never_comes_off_ends_the_crossing()
    {
        var trip = Started(Jump);
        GroundLink? rejected = null;
        var t = 0.0;
        for (; t < 12 && rejected == null; t += 1 / 30.0) rejected = trip.Tick(new TripSense(t, RunUp, 0, true, false, false, false)).Rejected;
        Assert.Equal(Jump, rejected);
        Assert.InRange(t, 5.9, 6.2);
    }

    [Fact]
    public void A_moved_goal_waits_for_verified_footing_and_restarts_from_the_landing()
    {
        var driver = new TripDriver();
        var request = new TripRequest(RunUp, Jump.To, 0.5f, false, true, false, false, false);
        driver.Go(request, 340, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Crossing, [Jump.From, Jump.To], Crossing: Jump)], false, "", null), 0);
        driver.Tick(new NavWorld(Feet(0, RunUp), 340));
        driver.Tick(new NavWorld(Feet(0.24, Vector3.Zero), 340, InjectedLastFrame: true));
        var air = new Vector3(0, 1.8f, 2);
        driver.Tick(new NavWorld(Feet(0.66, air, 4), 340));
        var newGoal = Jump.To + Vector3.UnitX * 12;
        var retarget = driver.Go(request with { From = air, To = newGoal }, 340, 0.67);
        Assert.Null(retarget.Plan);
        Assert.Equal(TripPhase.Crossing, driver.Trip?.Phase);
        Assert.Equal("new goal 12, 0, 4; working out the way after landing", driver.Trip!.RetargetLine(newGoal, retarget.Plan));
        driver.Tick(new NavWorld(Feet(0.9, Jump.To, 5), 340));
        driver.Tick(new NavWorld(Feet(1.07, Jump.To), 340));
        var replanned = driver.Tick(new NavWorld(Feet(1.08, Jump.To), 340));
        Assert.Equal(newGoal, replanned.Plan?.To);
        Assert.Equal(Jump.To, replanned.Plan?.From);
    }

    [Theory]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    [InlineData(false, false, 221)]
    public void Combat_flight_and_unrecognised_feet_states_do_not_send_input_or_blame_the_ledge(bool combat, bool flying, byte state)
    {
        var trip = Started(Jump);
        var order = trip.Tick(Feet(0, RunUp, state) with { InCombat = combat, Flying = flying });
        Assert.False(order.Move);
        Assert.Equal(TripPress.None, order.Press);
        Assert.Null(order.Rejected);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.True(trip.FailureRetryable);
    }

    [Fact]
    public void Only_persistent_jump_refusals_reject_the_link_and_replan_from_standing()
    {
        var trip = Started(Jump);
        trip.Tick(Feet(0, RunUp));
        Assert.Equal(TripPress.Jump, trip.Tick(Feet(0.24, Vector3.Zero)).Press);
        var refusal = trip.JumpRefused(0.24);
        Assert.False(refusal.Move);
        Assert.Null(refusal.Rejected);
        Assert.False(trip.Tick(Feet(0.30, Vector3.Zero)).Move);
        var retry = trip.Tick(Feet(0.5, Vector3.Zero));
        Assert.Equal(TripPress.Jump, retry.Press);
        var second = trip.JumpRefused(0.5);
        Assert.False(second.Move);
        Assert.Equal(Jump, second.Rejected);
        Assert.True(trip.Tick(Feet(0.6, Vector3.Zero)).Replan);
    }

    [Fact]
    public void Presses_the_game_refused_are_no_missed_jumps()
    {
        var trip = Started(Jump);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            // The next one each time.
            var next = Jump with { Id = Jump.Id + (uint)attempt + 1 };
            var plan = new TripPlan([new TripLeg(LegKind.Crossing, [next.From, next.To], Crossing: next)], false, "", null);
            trip.Tick(Feet(attempt, RunUp));
            Assert.Equal(TripPress.Jump, trip.Tick(Feet(attempt + 0.24, Jump.From)).Press);
            Assert.Null(trip.JumpRefused(attempt + 0.24).Rejected);
            Assert.Equal(TripPress.Jump, trip.Tick(Feet(attempt + 0.51, Jump.From)).Press);
            Assert.NotNull(trip.JumpRefused(attempt + 0.51).Rejected);
            if (attempt == 3) break;
            Assert.True(trip.Tick(Feet(attempt + 0.6, RunUp)).Replan);
            trip.Planned(plan, attempt + 0.7);
        }
        Assert.Equal(0, trip.Misses.Seen);
        // They end the trip all the same when it goes on like that.
        Assert.Equal((TripPhase.Failed, false), (trip.Phase, trip.FailureRetryable));
        Assert.EndsWith("Four take-offs came to nothing on this trip, so it stopped.", trip.Failure);
    }

    [Fact]
    public void A_player_jump_during_line_up_waits_for_ground_without_marking_the_link()
    {
        var trip = Started(Jump);
        trip.Tick(Feet(0, RunUp));
        var interrupted = trip.Tick(Feet(0.1, RunUp, 1));
        Assert.False(interrupted.Move);
        Assert.Null(interrupted.Rejected);
        Assert.False(trip.Tick(Feet(0.6, RunUp + Vector3.UnitY, 4)).Replan);
        Assert.True(trip.Tick(Feet(1, RunUp)).Replan);
    }

    [Fact]
    public void Missing_the_key_window_twice_excludes_the_link_for_this_visit_only()
    {
        var store = new LearnedStuck();
        var driver = new TripDriver(learning: new TripLearning(store, () => 100));
        var request = new TripRequest(RunUp, Jump.To, 0.5f, false, true, false, false, false);
        driver.Go(request, 340, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Crossing, [Jump.From, Jump.To], Crossing: Jump)], false, "", null), 0);
        DriverOrder Step(double t, float z) => driver.Tick(new NavWorld(Feet(t, new(0, 0, z)), 340, InjectedLastFrame: true));
        Step(0, -1.5f);
        Step(0.1, -0.8f);
        Assert.Null(Step(0.23, 0.24f).Rejected);
        Step(0.5, -1.5f);
        Step(0.6, -0.8f);
        var missed = Step(0.73, 0.24f);
        Assert.Equal(Jump, missed.Rejected);
        Assert.False(missed.Move);
        Assert.Empty(store.For(340, 100));
        Assert.NotNull(Step(0.8, 0.24f).Plan);
    }

    [Theory]
    [InlineData(LinkKind.Jump)]
    [InlineData(LinkKind.Drop)]
    public void A_rider_dismounts_before_a_foot_only_crossing_and_has_a_bounded_way_out(LinkKind kind)
    {
        var link = Jump with { Kind = kind };
        TripSense riding(double time) => Feet(time, RunUp) with { Mounted = true };
        var trip = Started(link);
        var first = trip.Tick(riding(0));
        Assert.False(first.Move);
        Assert.Equal(TripPress.Dismount, first.Press);
        Assert.Equal(TripPress.None, trip.Tick(riding(0.15)).Press);
        Assert.True(trip.Tick(Feet(0.2, RunUp)).Move);
        var stuck = Started(link);
        stuck.Tick(riding(0));
        Assert.Equal(TripPress.Dismount, stuck.Tick(riding(3.1)).Press);
        var rejected = stuck.Tick(riding(6.2));
        Assert.Equal(link, rejected.Rejected);
        Assert.False(rejected.Move);
        Assert.True(stuck.Tick(riding(6.3)).Replan);
    }

    [Fact]
    public void An_optional_mount_that_never_arrives_leaves_the_first_ground_crossing_on_foot()
    {
        var trip = Started(Jump);
        var plan = new TripPlan([new TripLeg(LegKind.Crossing, [Jump.From, Jump.To], Crossing: Jump)], true, "", null);
        trip.Planned(plan, 0);
        Assert.Equal(TripPress.Mount, trip.Tick(Feet(0, RunUp)).Press);
        Assert.Equal(TripPress.Mount, trip.Tick(Feet(5.1, RunUp)).Press);
        trip.Tick(Feet(10.2, RunUp));
        Assert.Equal(TripPhase.Crossing, trip.Phase);
        Assert.True(trip.Tick(Feet(10.3, RunUp)).Move);
    }

    [Fact]
    public void A_refused_jump_that_drifts_past_the_key_lines_up_and_lands()
    {
        var trip = Started(Jump);
        trip.Tick(Feet(0, RunUp));
        Assert.Equal(TripPress.Jump, trip.Tick(Feet(.2, Jump.From)).Press);
        Assert.False(trip.JumpRefused(.2).Move);
        var beyond = Jump.From + Vector3.UnitZ * .6f;
        var overshoot = trip.Tick(Feet(.5, beyond));
        Assert.Null(overshoot.Rejected);
        Assert.False(overshoot.Move);
        var lineUp = trip.Tick(Feet(.6, beyond));
        Assert.True(lineUp.Move);
        Assert.Equal(TripPress.None, lineUp.Press);
        trip.Tick(Feet(.9, RunUp));
        Assert.Equal(TripPress.Jump, trip.Tick(Feet(1.2, Jump.From)).Press);
        trip.Tick(Feet(1.5, Vector3.UnitY, 4));
        trip.Tick(Feet(2, Jump.To));
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    // The debug log's line for every ledge taken: Jog or Sprint, the pace before it, how it came out.

    private static TripSense Jogging(double t, Vector3 at, byte state = 0)
        => new(t, at, 0, false, false, false, state != 0, MoveState: state, Jogging: true);

    [Fact]
    public void A_jump_taken_logs_jog_the_pace_before_the_press_and_landing_on_the_planned_floor()
    {
        var trip = Started(Jump);
        trip.Tick(Jogging(0, RunUp));
        trip.Tick(Jogging(0.15, new(0, 0, -0.55f)));
        Assert.Equal(TripPress.Jump, trip.Tick(Jogging(0.24, Vector3.Zero)).Press);
        Assert.Null(trip.TakeLedgeLine());
        trip.Tick(Jogging(0.31, new(0, 0, 0.42f), 1));
        Glide(trip, 0.31, 1, new(0, 0, 0.42f), Jump.To, 4);
        trip.Tick(Jogging(1, Jump.To, 5));
        trip.Tick(Jogging(1.07, Jump.To));
        var line = trip.TakeLedgeLine();
        Assert.NotNull(line);
        Assert.Contains("jump 37", line);
        Assert.Contains("Jog on, Sprint off", line);
        // 1.5 yalms in 0.24 s before the press.
        Assert.Contains("6.3 y/s across before it", line);
        Assert.EndsWith("landed on the planned floor", line);
        Assert.Null(trip.TakeLedgeLine());
    }

    [Fact]
    public void A_drop_that_comes_down_elsewhere_logs_a_miss()
    {
        var link = new GroundLink(Vector3.Zero, new(0, -2, 2), LinkKind.Drop, false, 83);
        var trip = Started(link);
        trip.Tick(Feet(0, RunUp));
        trip.Tick(Feet(0.23, Vector3.Zero));
        trip.Tick(Feet(0.43, new(0, -0.1f, 1), 2));
        trip.Tick(Feet(0.73, new(0, -2, 2), 4));
        trip.Tick(Feet(0.81, new(0, -3, 2)));
        var line = trip.TakeLedgeLine();
        Assert.NotNull(line);
        Assert.Contains("drop 83", line);
        Assert.Contains("Jog off", line);
        Assert.Contains("missed: Came down away from the landing spot", line);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void A_target_moving_at_a_walk_off_changes_course_before_the_edge_or_after_landing(bool leftEdge, bool delayed, bool lateChange = false)
    {
        var edge = new Vector3(0, 0, 10);
        var below = new Vector3(0, -2, 11.5f);
        var goal = new Vector3(0, -2, 20);
        var request = new TripRequest(Vector3.Zero, goal, 1, false, true, false, false, false);
        var driver = new TripDriver();
        driver.Go(request, 133, 0);
        var trip = driver.Trip!;
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, edge, below, goal], Drop: 1)], false, "", null), 0);
        for (var i = 0; i <= 19; i++)
            Assert.True(Step(i / 12d, i * .5f * Vector3.UnitZ).Move);
        var latest = request with { From = edge - .5f * Vector3.UnitZ, To = goal + 4 * Vector3.UnitX };
        if (!leftEdge)
        {
            Assert.NotNull(driver.Go(latest, 133, 1.6).Plan);
            trip.ReleaseQuery(1.6);
            Assert.False(Step(1.65, latest.From).Move);
            Assert.Equal(TripPhase.Replanning, trip.Phase);
            return;
        }

        var falling = edge + new Vector3(0, -.5f, .5f);
        Step(1.66, edge);
        Assert.True(trip.NeedsFooting);
        Step(1.75, falling, 4);
        var observed = 1.75;
        if (lateChange)
        {
            observed = delayed ? 3.9 : 1.8;
            if (!delayed) falling = new Vector3(0, -1.5f, 11);
            Assert.Null(Step(observed, falling, 4).Plan);
            Assert.True(trip.TransferUnderWay);
            Assert.True(trip.NeedsFooting);
        }
        Assert.Null(driver.Go(latest with { From = falling }, 133, observed + .01, continuing: driver.ActiveRequest).Plan);
        Assert.Same(trip, driver.Trip);
        if (!lateChange) Assert.Null(Step(1.8, falling + new Vector3(0, -.5f, .4f), 4).Plan);
        var landing = delayed ? 4.2 : 1.9;
        if (delayed)
        {
            if (!lateChange) Assert.Null(Step(3.9, falling, 4).Plan);
            Assert.Null(Step(4.0, falling, 4).Plan);
        }
        else Assert.Null(Step(1.85, below, 4).Plan);
        var plan = Step(landing, below).Plan ?? Step(landing + .1, below).Plan;
        Assert.NotNull(plan);
        Assert.Equal(below, plan.From);
        Assert.Equal(latest.To, plan.To);
        // After a miss (not down in time) it has to go on standing until the new way is there.
        Assert.Equal(delayed, trip.NeedsFooting);
        Assert.Null(Step(landing + .2, below).Plan);

        DriverOrder Step(double time, Vector3 at, byte state = 0) => driver.Tick(new NavWorld(Feet(time, at, state), 133));
    }

    [Fact]
    public void A_walk_off_logs_when_the_walk_passes_its_edge_and_comes_down_on_its_floor()
    {
        var edge = new Vector3(0, 0, 10);
        var below = new Vector3(0, -2, 11.5f);
        var goal = new Vector3(0, -2, 20);
        var request = new TripRequest(Vector3.Zero, goal, 1, false, true, false, false, false);
        var trip = new Trip(request, 7, null);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, edge, below, goal], Drop: 1)], false, "", null), 0);
        var t = 0.0;
        var at = Vector3.Zero;
        string? line = null;
        for (var i = 0; i < 200 && line == null && !trip.Over; i++)
        {
            var o = trip.Tick(Jogging(t, at));
            if (o.Move)
            {
                var step = Heading.Direction(o.Heading) * (7.2f / 30);
                at += new Vector3(step.X, 0, step.Z);
                // Past the edge the character falls to the floor below.
                if (at.Z > edge.Z + 0.3f) at.Y = MathF.Max(-2, at.Y - 0.4f);
            }
            t += 1 / 30.0;
            line = trip.TakeLedgeLine();
        }
        Assert.NotNull(line);
        Assert.Contains("walk-off", line);
        Assert.Contains("Jog on", line);
        Assert.Contains("7.2 y/s across before it", line);
        Assert.EndsWith("landed on the planned floor", line);
    }

    // A walk-off's landing: on the way only, and nothing walked on along the old way without one.

    private static readonly Vector3 Edge = new(0, 0, 10), Below = new(0, -2, 11.5f), WalkEnd = new(0, -2, 40);

    /// <summary>A walk over the edge at 10 yalms onto the floor 2 lower, walked until it is falling (at 1.75 s). Two legs: the first ends right below.</summary>
    private static Trip WalkedOff(GroundTo? groundTo = null, bool twoLegs = false)
    {
        var trip = new Trip(new TripRequest(Vector3.Zero, WalkEnd, 1, false, true, false, false, false), 7, null, groundTo: groundTo);
        trip.Planned(new TripPlan(twoLegs
            ? [new TripLeg(LegKind.Walk, [Vector3.Zero, Edge, Below], Drop: 1), new TripLeg(LegKind.Walk, [Below, WalkEnd])]
            : [new TripLeg(LegKind.Walk, [Vector3.Zero, Edge, Below, WalkEnd], Drop: 1)], false, "", null), 0);
        StepOff(trip, 0);
        return trip;
    }

    private static void StepOff(Trip trip, double from)
    {
        for (var i = 0; i <= 20; i++) Assert.True(trip.Tick(Feet(from + i / 12d, i * .5f * Vector3.UnitZ)).Move);
        trip.Tick(Feet(from + 1.7, new Vector3(0, -.1f, 10.3f), 2));
        trip.Tick(Feet(from + 1.75, new Vector3(0, -.5f, 10.5f), 4));
        Assert.Null(trip.TakeLedgeLine());
    }

    [Theory]
    [InlineData(1.2f, false)] // near the way, but the map doesn't join them
    [InlineData(2.5f, true)] // too far off it to be on it
    public void Another_floor_as_high_as_the_planned_one_is_no_landing(float beside, bool joined)
    {
        var trip = WalkedOff((_, to) => joined || MathF.Abs(to.X) < 1);
        var at = Below + beside * Vector3.UnitX;
        var order = trip.Tick(Feet(2, at));
        Assert.StartsWith("missed", trip.TakeLedgeLine()!.Split("; ")[^1]);
        // Let go at once, and the new way is asked for from there.
        Assert.False(order.Move);
        Assert.True(order.Replan);
        for (var t = 2.05; t < 3; t += .05) Assert.False(trip.Tick(Feet(t, at)).Move);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [at, WalkEnd])], false, "", null), 3);
        Assert.True(trip.Tick(Feet(3.05, at)).Move);
    }

    [Theory]
    [InlineData(0f, 11.5f)] // where the way comes down
    [InlineData(0f, 10.6f)] // right under the edge
    [InlineData(0f, 16f)] // carried on along the way
    [InlineData(0.4f, 13f)] // beside it, closer than the map keeps off a wall: not asked
    [InlineData(1.2f, 13f)] // further beside it, on ground the map joins to it
    public void A_landing_by_the_way_on_the_planned_floor_walks_on(float beside, float along)
    {
        var trip = WalkedOff((_, to) => to.X >= 1);
        var order = trip.Tick(Feet(2, new Vector3(beside, -2, along)));
        Assert.EndsWith("landed on the planned floor", trip.TakeLedgeLine());
        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.True(order.Move);
        Assert.False(order.Replan);
    }

    [Fact]
    public void A_step_of_the_rock_on_the_way_down_is_walked_over()
    {
        var trip = WalkedOff();
        for (var t = 1.8; t < 2.1; t += .05) Assert.True(trip.Tick(Feet(t, new Vector3(.3f, -1, 10.8f))).Move);
        Assert.Null(trip.TakeLedgeLine());
        trip.Tick(Feet(2.15, new Vector3(.3f, -1.5f, 11.2f), 4));
        Assert.True(trip.Tick(Feet(2.3, Below)).Move);
        Assert.EndsWith("landed on the planned floor", trip.TakeLedgeLine());
    }

    [Theory]
    [InlineData(false)] // held up on the edge: its feet never left it
    [InlineData(true)] // hanging in the air
    public void Without_a_landing_in_time_the_old_way_is_not_walked_on(bool inTheAir)
    {
        var trip = WalkedOff();
        var at = inTheAir ? new Vector3(0, -.5f, 10.5f) : new Vector3(0, 0, 10.4f);
        var state = inTheAir ? (byte)4 : (byte)0;
        var t = 1.8;
        while (trip.Phase == TripPhase.Walk && t < 6)
        {
            trip.Tick(Feet(t, at, state));
            t += .05;
        }
        Assert.InRange(t, 3.5, 3.9);
        Assert.Contains("missed: not down on the planned floor after 2 s", trip.TakeLedgeLine());
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        for (var end = t + 1; t < end; t += .05)
        {
            var order = trip.Tick(Feet(t, at, state));
            Assert.False(order.Move);
            // Asked for from firm ground only.
            if (inTheAir) Assert.False(order.Replan);
        }
        if (!inTheAir) return;
        Assert.True(trip.Tick(Feet(t, Below)).Replan);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_leg_that_ends_in_the_fall_waits_for_the_landing(bool onItsFloor)
    {
        var trip = WalkedOff(twoLegs: true);
        // Over the leg's end, still falling: the next leg doesn't begin.
        for (var t = 1.8; t < 2; t += .05)
        {
            Assert.False(trip.Tick(Feet(t, Below + .3f * Vector3.UnitY, 4)).Move);
            Assert.Equal(0, trip.Leg);
        }
        var at = onItsFloor ? Below : Below - 1.5f * Vector3.UnitY;
        var order = trip.Tick(Feet(2.05, at));
        if (!onItsFloor)
        {
            Assert.Contains("missed", trip.TakeLedgeLine());
            Assert.True(order.Replan);
            return;
        }
        Assert.EndsWith("landed on the planned floor", trip.TakeLedgeLine());
        Assert.Equal((TripPhase.Walk, 1), (trip.Phase, trip.Leg));
        Assert.True(trip.Tick(Feet(2.1, at)).Move);
    }

    [Fact]
    public void Three_missed_walk_offs_end_the_trip()
    {
        var trip = WalkedOff();
        var wrong = Below - 1.5f * Vector3.UnitY;
        for (var miss = 1; ; miss++)
        {
            var landed = trip.Tick(Feet(miss * 10 - 8, wrong));
            Assert.False(landed.Move);
            if (miss == 3) break;
            Assert.True(landed.Replan);
            trip.TakeLedgeLine();
            // Back on top, over the same edge again.
            trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, Edge, Below, WalkEnd], Drop: 1)], false, "", null), miss * 10 - .1);
            StepOff(trip, miss * 10);
        }
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("Came down away from the landing spot", trip.Failure);
    }

    [Fact]
    public void A_fall_that_ends_within_the_asked_range_of_the_goal_has_arrived()
    {
        // Down beside the way, but as near the goal as was asked for: nothing to work out again.
        var goal = new Vector3(0, -2, 13);
        var trip = new Trip(new TripRequest(Vector3.Zero, goal, 3, false, true, false, false, false), 7, null, groundTo: (_, _) => false);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, Edge, Below, goal], Drop: 1)], false, "", null), 0);
        for (var i = 0; i <= 20; i++) trip.Tick(Feet(i / 12d, i * .5f * Vector3.UnitZ));
        for (var t = 1.7; t < 1.95; t += .05) trip.Tick(Feet(t, new Vector3(.8f, -1.5f, 11.8f), 4));
        Assert.False(trip.Over);
        trip.Tick(Feet(2, new Vector3(.8f, -2, 12)));
        trip.Tick(Feet(2.05, new Vector3(.8f, -2, 12)));
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Fact]
    public void A_trip_stopped_mid_jump_still_says_how_its_jump_ended()
    {
        var driver = new TripDriver();
        var request = new TripRequest(RunUp, Jump.To, 1, false, true, false, false, false);
        driver.Go(request, 340, 0);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Crossing, [Jump.From, Jump.To], Crossing: Jump)], false, "", null), 0);
        driver.Tick(new NavWorld(Feet(0, RunUp), 340));
        driver.Tick(new NavWorld(Feet(0.15, new(0, 0, -0.55f)), 340, InjectedLastFrame: true));
        Assert.Equal(TripPress.Jump, driver.Tick(new NavWorld(Feet(0.24, Vector3.Zero), 340, InjectedLastFrame: true)).Press);
        // Stopped from outside while in the air (a new goal waits for the landing; the player taking over, a zone change, stop it).
        driver.Stop(new NavFailure("The player took over."), 0.3);
        var line = driver.TakeEndedLedge();
        Assert.NotNull(line);
        Assert.Contains("jump 37", line);
        Assert.Contains("the trip stopped", line);
        Assert.Null(driver.TakeEndedLedge());
    }

    [Fact]
    public void The_ground_that_keeps_changing_is_asked_for_again()
    {
        var goal = Jump.To + Vector3.UnitZ * 40;
        var plan = new TripPlan([new TripLeg(LegKind.Walk, [Jump.To, goal])], false, "", null);
        var trip = new Trip(new TripRequest(Jump.To, goal, 1, false, true, false, false, false), 7, null);
        trip.Planned(plan, 0);
        for (var t = 1; t <= 3; t++)
        {
            trip.MapChanged(t);
            Assert.Equal(TripPhase.Replanning, trip.Phase);
            trip.Tick(Feet(t + 0.1, Jump.To));
            trip.Planned(plan, t + 0.2);
        }
        trip.MapChanged(4);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        // It may well have settled a moment later.
        Assert.True(trip.FailureRetryable);
    }
}
