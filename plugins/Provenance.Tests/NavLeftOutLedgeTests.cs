using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;
using static Provenance.Tests.LedgeCases;

namespace Provenance.Tests;

/// <summary>Which ledges a trip leaves out after one went wrong.</summary>
public class NavLeftOutLedgeTests
{
    private static readonly LedgeTerms OnFoot = new(false, false, false);

    [Theory]
    [MemberData(nameof(Stages), MemberType = typeof(LedgeCases))]
    public void Only_a_miss_that_was_seen_leaves_a_ledge_out_at_once(Stage stage, LinkKind kind, bool mounted)
    {
        var (driver, link) = Under(stage, kind, mounted);
        GoWrong(driver, link, stage, mounted);
        var leftOut = driver.Trip!.Misses.LeftOut;
        Assert.Equal(WasSeen(stage, kind), leftOut.Has(link.Id, link.From, new(mounted, false, false)));
        Assert.False(leftOut.Has(link.Id, link.From, new(!mounted, false, false)));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    public void A_miss_that_was_seen_leaves_the_ledge_out_only_the_way_it_was_taken(bool mounted, bool jog, bool sprint)
    {
        var link = mounted ? Drop : Jump;
        var trip = Started(link);
        TripSense Going(double t, Vector3 at, byte state = 0) => Feet(t, at, state) with { Mounted = mounted, Jogging = jog, Sprinting = sprint };
        trip.Tick(Going(0, RunUp));
        for (var t = .2; t < .35; t += .05) trip.Tick(Going(t, new(0, 0, (float)(t - .3) * 6)));
        trip.Tick(Going(.4, Vector3.Zero));
        trip.Tick(Going(.5, new Vector3(0, 1, 1.5f), 4));
        // Sprint running out in the air changes nothing about how it was taken.
        trip.Tick(Going(1, WrongFloor) with { Sprinting = false });
        Assert.EndsWith($"left out {new LedgeTerms(mounted, jog, sprint)} for the rest of this trip", trip.TakeLedgeLine());
        Assert.Null(trip.TakeLedgeLine());
        Assert.Equal(1, trip.Misses.Seen);
        var ways = new LedgeTerms[] { OnFoot, new(false, true, false), new(false, true, true), new(false, false, true), new(true, false, false) };
        foreach (var way in ways)
        {
            // Only the drop is checked for mounts: for the jump a rider gets off and goes on foot.
            var same = mounted ? way.Mounted : way == new LedgeTerms(false, jog, sprint) || way.Mounted && !jog && !sprint;
            Assert.Equal(same, trip.Misses.LeftOut.Links(way)?.Contains(link.Id) == true);
        }
    }

    [Fact]
    public void A_refused_jump_gets_one_fresh_try_and_is_left_out_after_that()
    {
        var trip = Started(Jump);
        void RefuseTwice(double from)
        {
            trip.Tick(Feet(from, RunUp));
            Assert.Equal(TripPress.Jump, trip.Tick(Feet(from + .24, Vector3.Zero)).Press);
            trip.JumpRefused(from + .24);
            Assert.Equal(TripPress.Jump, trip.Tick(Feet(from + .51, Vector3.Zero)).Press);
            trip.JumpRefused(from + .51);
            Assert.True(trip.Tick(Feet(from + .6, Vector3.Zero)).Replan);
        }
        RefuseTwice(0);
        Assert.Null(trip.Misses.LeftOut.Links(OnFoot));
        trip.Planned(Over(Jump), 1);
        RefuseTwice(1);
        Assert.Contains(Jump.Id, trip.Misses.LeftOut.Links(OnFoot)!);
        Assert.Contains(Jump.Id, trip.Misses.LeftOut.Links(new(false, true, true))!);
    }

    [Fact]
    public void A_mount_that_will_not_be_got_off_bans_nothing_the_first_time()
    {
        var trip = Started(Jump);
        double t = 0;
        TripOrder order = default;
        for (; t < 20 && !order.Replan; t += .1)
        {
            order = trip.Tick(Feet(t, RunUp) with { Mounted = true });
            Assert.False(order.Move);
        }
        Assert.InRange(t, 6, 9);
        Assert.Null(trip.Misses.LeftOut.Links(new(true, false, false)));
    }

    [Fact]
    public void A_way_over_a_ledge_missed_the_same_way_before_turns_back_at_it()
    {
        // Missed on foot; the next way was worked out with Sprint on, which ran out before the ledge.
        var trip = Started(Jump);
        Leave(trip);
        trip.Tick(Feet(1, WrongFloor));
        trip.Tick(Feet(1.05, WrongFloor));
        for (var time = 0; time < 2; time++)
        {
            var from = 2 + time;
            trip.Planned(Over(Jump), from);
            Assert.True(trip.Tick(Feet(from, RunUp) with { Sprinting = true }).Move);
            Assert.False(trip.Tick(Feet(from + .1, RunUp)).Move);
            Assert.True(trip.Tick(Feet(from + .2, RunUp)).Replan);
            // Turned back twice: no way takes it any more, Sprint or not.
            Assert.Equal(time == 1, trip.Misses.LeftOut.Links(new(false, false, true)) != null);
        }
        Assert.Equal(1, trip.Misses.Seen);
    }

    [Fact]
    public void A_missed_walk_off_is_left_out_near_the_same_edge_only()
    {
        var trip = new Trip(new TripRequest(Vector3.Zero, Goal, 1, false, true, false, false, false), 7, null);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, new(0, 0, 10), new(0, -2, 11.5f), new(0, -2, 40)], Drop: 1)], false, "", null), 0);
        for (var i = 0; i <= 20; i++) trip.Tick(Feet(i / 12d, i * .5f * Vector3.UnitZ));
        trip.Tick(Feet(1.75, new Vector3(0, -.5f, 10.5f), 4));
        trip.Tick(Feet(2.2, new Vector3(0, -5, 12)));
        var kept = trip.Misses.LeftOut;
        Assert.True(kept.Has(null, new(1, 0, 10), OnFoot));
        Assert.False(kept.Has(null, new(1, 0, 10), new(true, false, false)));
        Assert.False(kept.Has(null, new(5, 0, 10), OnFoot));
        Assert.Null(kept.Links(OnFoot));
        // Sprint may be over by the time the edge is there.
        Assert.True(kept.ShutsWalkOff(new(1, 0, 10), new(false, false, true)));
        Assert.False(kept.ShutsWalkOff(new(1, 0, 10), new(true, false, false)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a window holds it at the edge
    public void An_edge_never_gone_over_is_left_out_unless_a_window_was_open(bool occupied)
    {
        var trip = new Trip(new TripRequest(Vector3.Zero, Goal, 1, false, true, false, false, false), 7, null);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, new(0, 0, 10), new(0, -2, 11.5f), new(0, -2, 40)], Drop: 1)], false, "", null), 0);
        for (var i = 0; i <= 20; i++) trip.Tick(Feet(i / 12d, i * .5f * Vector3.UnitZ));
        trip.Tick(Feet(1.75, new Vector3(0, -.1f, 10.4f)));
        for (var t = 1.8; t < 5 && trip.Phase == TripPhase.Walk; t += .1) trip.Tick(Feet(t, new Vector3(0, 0, 10.4f)) with { Busy = occupied });
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(!occupied, trip.Misses.LeftOut.Has(null, new(0, 0, 10), OnFoot));
    }

    [Fact]
    public void A_trip_left_without_a_way_says_that_a_ledge_was_missed_before()
    {
        var driver = new TripDriver();
        driver.Go(new TripRequest(RunUp, Goal, 1, false, true, false, false, false), Zone, 0);
        NavMissCountTests.MissOnce(driver, 0);
        driver.Planned(TripPlan.Fail("No way there: no way."), 1.2);
        Assert.Equal("No way there: no way. A jump, drop or ledge went wrong earlier on this trip and isn't tried the same way again.", driver.Failure?.Text ?? driver.Trip!.Failure);
    }
}
