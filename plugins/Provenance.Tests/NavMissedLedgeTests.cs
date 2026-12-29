using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;
using static Provenance.Tests.LedgeCases;

namespace Provenance.Tests;

/// <summary>What a trip does once a jump, a drop or a walk off a ledge has gone wrong, at every stage of it.</summary>
public class NavMissedLedgeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_landing_on_another_floor_lets_go_and_voids_the_old_way(bool mounted)
    {
        var trip = Started(mounted ? Drop : Jump);
        Leave(trip, mounted);
        var landed = trip.Tick(Feet(1, WrongFloor) with { Mounted = mounted });
        Assert.False(landed.Move);
        Assert.True(trip.Tick(Feet(1.05, WrongFloor) with { Mounted = mounted }).Replan);
        for (var t = 1.1; t < 4; t += .1) Assert.False(trip.Tick(Feet(t, WrongFloor) with { Mounted = mounted }).Move);
        trip.Planned(Walk(WrongFloor), 4);
        Assert.True(trip.Tick(Feet(4.1, WrongFloor) with { Mounted = mounted }).Move);
    }

    [Fact]
    public void Below_the_landing_floor_nothing_is_pushed_on()
    {
        var trip = Started(Jump);
        Leave(trip);
        Assert.True(trip.Tick(Feet(.7, new Vector3(0, .5f, 2.5f), 4)).Move);
        Assert.False(trip.Tick(Feet(.9, new Vector3(0, -1, 3), 5)).Move);
    }

    [Fact]
    public void Below_everything_a_walk_off_leads_to_nothing_is_pushed_on()
    {
        var trip = new Trip(new TripRequest(Vector3.Zero, Goal, 1, false, true, false, false, false), 7, null);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, new(0, 0, 10), new(0, -2, 11.5f), new(0, -3, 40)], Drop: 1)], false, "", null), 0);
        for (var i = 0; i <= 20; i++) trip.Tick(Feet(i / 12d, i * .5f * Vector3.UnitZ));
        Assert.True(trip.Tick(Feet(1.75, new Vector3(0, -1.8f, 10.8f), 4)).Move);
        // Lower than its foot, but not yet than where the way goes on to.
        Assert.True(trip.Tick(Feet(1.8, new Vector3(0, -2.8f, 11), 4)).Move);
        Assert.False(trip.Tick(Feet(1.85, new Vector3(0, -3.7f, 11.2f), 4)).Move);
        Assert.False(trip.Over);
        Assert.True(trip.Tick(Feet(2, new Vector3(0, -6, 11.5f))).Replan);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_landing_in_water_is_ground_enough_to_plan_from(bool under)
    {
        var trip = Started(Jump);
        Leave(trip);
        // The feet's state says nothing in the water.
        var wet = Feet(1, WrongFloor, 4) with { Swimming = !under, Diving = under };
        Assert.False(trip.Tick(wet).Move);
        Assert.False(trip.Over);
        Assert.True(trip.Tick(wet with { Time = 1.1 }).Replan);
    }

    [Fact]
    public void A_walk_off_that_ends_in_water_is_planned_again_from_there()
    {
        var trip = new Trip(new TripRequest(Vector3.Zero, Goal, 1, false, true, false, false, false), 7, null);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, new(0, 0, 10), new(0, -2, 11.5f), new(0, -2, 40)], Drop: 1)], false, "", null), 0);
        for (var i = 0; i <= 20; i++) trip.Tick(Feet(i / 12d, i * .5f * Vector3.UnitZ));
        trip.Tick(Feet(1.75, new Vector3(0, -.5f, 10.5f), 4));
        var order = trip.Tick(Feet(2, new Vector3(0, -5, 12), 4) with { Swimming = true });
        Assert.False(order.Move);
        Assert.True(order.Replan);
    }

    [Fact]
    public void Losing_the_ground_again_while_the_new_way_is_worked_out_asks_afresh_from_the_next_ground()
    {
        var driver = new TripDriver();
        driver.Go(new TripRequest(RunUp, Goal, 1, false, true, false, false, false), Zone, 0);
        driver.Planned(Over(Jump), 0);
        var trip = driver.Trip!;
        Leave(trip);
        DriverOrder Step(double t, Vector3 at, byte state = 0) => driver.Tick(new NavWorld(Feet(t, at, state), Zone));
        Step(1, WrongFloor);
        Assert.NotNull(Step(1.05, WrongFloor).Plan);
        var owner = trip.ReleaseQuery(1.05);
        // The slope doesn't hold: the feet slide off it.
        Assert.True(trip.NeedsFooting);
        Assert.Null(Step(1.2, WrongFloor - Vector3.UnitY, 4).Plan);
        Assert.False(driver.PlannedFor(owner, Walk(WrongFloor), new RoutePlanWindow(1.05, null), 1.3, out _, inAir: false));
        Assert.False(Step(1.35, WrongFloor - 2 * Vector3.UnitY, 4).Move);
        var below = WrongFloor - 3 * Vector3.UnitY;
        Assert.Equal(below, Step(1.5, below).Plan?.From);
    }

    [Fact]
    public void Without_firm_ground_within_three_seconds_the_trip_ends_for_good_with_the_reason()
    {
        var trip = Started(Jump);
        Leave(trip);
        trip.Tick(Feet(1, WrongFloor));
        double t = 1.1;
        for (; !trip.Over && t < 20; t += .1) Assert.False(trip.Tick(Feet(t, WrongFloor - (float)t * Vector3.UnitY, 4)).Move);
        Assert.InRange(t, 4, 4.4);
        Assert.Equal("The character did not reach the ground after leaving the ledge.", trip.Failure);
        Assert.False(trip.FailureRetryable);
    }

    [Theory]
    [InlineData(false)] // comes down where it was to
    [InlineData(true)] // comes down elsewhere
    public void A_fight_that_starts_in_the_air_waits_for_the_landing(bool missed)
    {
        var trip = Started(Jump);
        Leave(trip);
        trip.Tick(Feet(.7, new Vector3(0, .5f, 2.5f), 4) with { InCombat = true });
        Assert.False(trip.Over);
        var at = missed ? WrongFloor : Jump.To;
        trip.Tick(Feet(1, at) with { InCombat = true });
        var next = trip.Tick(Feet(1.1, at) with { InCombat = true });
        Assert.Equal(missed, next.Replan);
        Assert.Equal(!missed, next.Move);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_miss_with_a_new_goal_or_a_changed_map_meanwhile_plans_once_from_the_landing(bool newGoal)
    {
        var driver = new TripDriver();
        var request = new TripRequest(RunUp, Goal, 1, false, true, false, false, false);
        driver.Go(request, Zone, 0);
        driver.Planned(Over(Jump), 0);
        var trip = driver.Trip!;
        Leave(trip);
        var goal = newGoal ? Goal + 5 * Vector3.UnitX : Goal;
        if (newGoal) Assert.Null(driver.Go(request with { From = new(0, 1, 1.5f), To = goal }, Zone, .6).Plan);
        else trip.MapChanged(.6);
        DriverOrder Step(double t) => driver.Tick(new NavWorld(Feet(t, WrongFloor), Zone));
        var first = Step(1);
        var plan = first.Plan ?? Step(1.05).Plan;
        Assert.Equal((WrongFloor, goal), (plan!.From, plan.To));
        Assert.Null(Step(1.1).Plan);
        driver.Planned(Walk(WrongFloor), 1.2);
        Assert.True(Step(1.3).Move);
    }

    [Theory]
    [MemberData(nameof(Stages), MemberType = typeof(LedgeCases))]
    public void Whatever_goes_wrong_at_a_ledge_nothing_walks_on_and_the_trip_never_hangs(Stage stage, LinkKind kind, bool mounted)
    {
        var (driver, link) = Under(stage, kind, mounted);
        var state = GoWrong(driver, link, stage, mounted);
        // Nobody answers the question for a new way: it stands still, and ends within the minute.
        var asked = false;
        var began = state.Time;
        for (var t = began + .05; driver.Busy; t += .05)
        {
            var order = driver.Tick(new NavWorld(state with { Time = t, Busy = false }, Zone));
            Assert.False(order.Move);
            asked |= order.Plan != null;
            Assert.True(t - began < 61);
        }
        Assert.Equal(stage != Stage.StuckInTheAir, asked);
        Assert.NotNull(driver.Failure);
    }

    [Theory]
    [MemberData(nameof(Stages), MemberType = typeof(LedgeCases))]
    public void After_whatever_went_wrong_at_a_ledge_the_new_way_is_walked(Stage stage, LinkKind kind, bool mounted)
    {
        var (driver, link) = Under(stage, kind, mounted);
        var state = GoWrong(driver, link, stage, mounted) with { MoveState = 0, Busy = false };
        var asked = false;
        for (var t = state.Time + .05; t < state.Time + .3; t += .05) asked |= driver.Tick(new NavWorld(state with { Time = t }, Zone)).Plan != null;
        // Asked while the ledge went wrong, or now.
        Assert.True(asked || driver.Trip!.Phase == TripPhase.Replanning);
        driver.Planned(Walk(state.Position), state.Time + .3);
        Assert.True(driver.Tick(new NavWorld(state with { Time = state.Time + .35 }, Zone)).Move);
    }

    [Theory]
    [InlineData(.1, false)] // lining up
    [InlineData(.6, false)] // in the air
    [InlineData(1.2, true)] // the new way being worked out
    public void The_players_own_input_ends_it_at_once(double at, bool missed)
    {
        var driver = new TripDriver();
        driver.Go(new TripRequest(RunUp, Goal, 1, false, true, false, false, false), Zone, 0);
        driver.Planned(Over(Jump), 0);
        if (at > .5) Leave(driver.Trip!);
        else driver.Tick(new NavWorld(Feet(0, RunUp), Zone));
        if (missed) driver.Tick(new NavWorld(Feet(1, WrongFloor), Zone));
        var order = driver.Tick(new NavWorld(Feet(at, missed ? WrongFloor : RunUp, missed || at < .5 ? (byte)0 : (byte)4), Zone, Input: InputSeen.Player));
        Assert.Equal(DriverOrder.Off, order);
        Assert.False(driver.Busy);
        Assert.True(driver.Failure?.ByPlayer);
        // Nothing of it is taken up again.
        Assert.Equal(DriverOrder.Off, driver.Tick(new NavWorld(Feet(at + .1, WrongFloor), Zone)));
    }

    [Fact]
    public void A_talk_while_the_ground_is_waited_for_does_not_use_up_its_time()
    {
        var driver = new TripDriver();
        driver.Go(new TripRequest(RunUp, Goal, 1, false, true, false, false, false), Zone, 0);
        NavMissCountTests.MissOnce(driver, 0);
        void Falling(double from, double to, bool talking = false)
        {
            for (var t = from; t < to; t += .1) driver.Tick(new NavWorld(Feet(t, WrongFloor, 4), Zone, Talking: talking));
        }
        Falling(1.1, 3);
        Falling(3, 9, talking: true);
        Falling(9, 10);
        Assert.True(driver.Busy);
        Falling(10, 10.5);
        Assert.StartsWith("The character did not reach the ground", driver.Failure!.Text);
    }
}
