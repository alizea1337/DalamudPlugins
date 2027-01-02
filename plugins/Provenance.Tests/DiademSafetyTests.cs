using System;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class DiademSafetyTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_late_Diadem_arrival_waits_out_the_opening_scene_before_the_first_worker()
    {
        var arrival = new DiademArrival();
        var by = Now + DiademOrder.LoadLimit;
        DiademArrival.Result Frame(int s, uint zone, bool busy = false, uint load = 2) =>
            arrival.Observe(Now.AddSeconds(s), by, (zone, load), 939, busy, boundByDuty: true);

        Assert.Equal(DiademArrival.Result.Travelling, Frame(0, 886));
        Assert.Equal(DiademArrival.Result.Settling, Frame(76, 939));
        Assert.True(arrival.Seen);
        Assert.Equal(DiademArrival.Result.Settling, Frame(77, 939, true));
        Assert.Equal(DiademArrival.Result.Settling, Frame(81, 939));
        Assert.Equal(DiademArrival.Result.Settling, Frame(82, 939, load: 3));
        Assert.Equal(DiademArrival.Result.Settling, Frame(83, 939, load: 3));
        Assert.Equal(DiademArrival.Result.Arrived, Frame(84, 939, load: 3));
    }

    [Fact]
    public void The_Firmament_can_load_before_the_duty_flag_clears()
    {
        var arrival = new DiademArrival();
        var by = Now + DiademOrder.LoadLimit;
        DiademArrival.Result Frame(int s, bool bound) =>
            arrival.Observe(Now.AddSeconds(s), by, (886, 1), 886, busy: false, bound);

        Assert.Equal(DiademArrival.Result.Settling, Frame(118, true));
        Assert.Equal(DiademArrival.Result.Settling, Frame(121, true));
        Assert.Equal(DiademArrival.Result.Settling, Frame(122, false));
        Assert.Equal(DiademArrival.Result.Arrived, Frame(124, false));
    }

    [Theory]
    [InlineData(939)]
    [InlineData(886)]
    public void A_transient_zero_territory_keeps_the_observed_crossing_but_restarts_settling(uint destination)
    {
        var arrival = new DiademArrival();
        var by = Now + DiademOrder.LoadLimit;
        DiademArrival.Result Frame(int s, uint zone) => arrival.Observe(Now.AddSeconds(s), by, (zone, 2),
            destination, busy: zone == 0, boundByDuty: destination == 939);

        Assert.Equal(DiademArrival.Result.Settling, Frame(118, destination));
        Assert.Equal(DiademArrival.Result.Settling, Frame(119, 0));
        Assert.Equal(DiademArrival.Result.Settling, Frame(120, destination));
        Assert.Equal(DiademArrival.Result.Arrived, Frame(122, destination));
        var stuck = new DiademArrival();
        Assert.Equal(DiademArrival.Result.Settling, stuck.Observe(Now, by, (0, 1), destination, true, false));
        Assert.Equal(DiademArrival.Result.TimedOut, stuck.Observe(by, by, (0, 1), destination, true, false));
    }

    [Theory]
    [InlineData(939)]
    [InlineData(886)]
    public void A_withheld_frame_restarts_settling_without_losing_the_destination_or_extending_its_limit(uint destination)
    {
        var arrival = new DiademArrival();
        var by = Now + DiademOrder.LoadLimit;
        DiademArrival.Result Frame(int s) => arrival.Observe(Now.AddSeconds(s), by, (destination, 2),
            destination, busy: false, boundByDuty: destination == 939);

        Assert.Equal(DiademArrival.Result.Settling, Frame(118));
        arrival.Pause(Now.AddSeconds(119), by, atDestination: false);
        Assert.True(arrival.Seen);
        Assert.Equal(DiademArrival.Result.Settling, Frame(120));
        Assert.Equal(DiademArrival.Result.Arrived, Frame(122));
        arrival.Pause(Now.AddSeconds(177), by, atDestination: true);
        Assert.Equal(DiademArrival.Result.TimedOut, Frame(178));
    }

    [Fact]
    public void The_destination_can_be_seen_before_the_bags_are_ready_but_never_after_the_deadline()
    {
        var by = Now + DiademOrder.LoadLimit;
        var early = new DiademArrival();
        early.Pause(Now.AddSeconds(118), by, atDestination: true);
        Assert.True(early.Seen);
        Assert.Equal(DiademArrival.Result.Settling, early.Observe(Now.AddSeconds(121), by, (939, 2), 939, false, true));
        Assert.Equal(DiademArrival.Result.Arrived, early.Observe(Now.AddSeconds(123), by, (939, 2), 939, false, true));

        var late = new DiademArrival();
        late.Pause(Now.AddSeconds(118), by, atDestination: false);
        late.Pause(by, by, atDestination: true);
        Assert.False(late.Seen);
        Assert.Equal(DiademArrival.Result.TimedOut, late.Observe(Now.AddSeconds(121), by, (939, 2), 939, false, true));
    }

    [Theory]
    [InlineData(939)]
    [InlineData(886)]
    public void Seeing_the_destination_during_a_long_load_preserves_the_full_settling_budget(uint destination)
    {
        var by = Now + DiademOrder.LoadLimit;
        var arrival = new DiademArrival();
        DiademArrival.Result Frame(int s, bool busy) =>
            arrival.Observe(Now.AddSeconds(s), by, (destination, 2), destination, busy, destination == 939);

        arrival.Pause(Now.AddSeconds(5), by, atDestination: true);
        Assert.True(arrival.Seen);
        arrival.Pause(Now.AddSeconds(119), by, atDestination: false);
        Assert.Equal(DiademArrival.Result.Settling, Frame(121, true));
        Assert.Equal(DiademArrival.Result.Settling, Frame(165, false));
        Assert.Equal(DiademArrival.Result.Arrived, Frame(167, false));
        Assert.Equal(DiademArrival.Result.TimedOut, Frame(181, true));

        var stuck = new DiademArrival();
        stuck.Pause(Now.AddSeconds(5), by, atDestination: true);
        stuck.Pause(Now.AddSeconds(119), by, atDestination: true);
        Assert.Equal(DiademArrival.Result.TimedOut,
            stuck.Observe(Now.AddSeconds(125), by, (destination, 2), destination, false, false));
    }

    [Fact]
    public void Arrival_needs_the_expected_territory_and_does_not_restart_registration_after_a_zone_change()
    {
        var arrival = new DiademArrival();
        var by = Now + DiademOrder.LoadLimit;
        DiademArrival.Result Frame(int s, uint zone) =>
            arrival.Observe(Now.AddSeconds(s), by, (zone, 1), 939, false, false);

        Assert.Equal(DiademArrival.Result.Travelling, Frame(1, 901));
        Assert.Equal(DiademArrival.Result.Travelling, Frame(2, 929));
        Assert.False(arrival.Seen);
        Assert.Equal(DiademArrival.Result.Settling, Frame(3, 939));
        Assert.Equal(DiademArrival.Result.Changed, Frame(4, 886));
    }

    [Fact]
    public void Loading_and_a_never_ending_opening_scene_each_have_a_hard_limit()
    {
        var by = Now + DiademOrder.LoadLimit;
        var arrival = new DiademArrival();
        Assert.Equal(DiademArrival.Result.TimedOut, arrival.Observe(by, by, (886, 1), 939, false, false));
        var scene = new DiademArrival();
        Assert.Equal(DiademArrival.Result.Settling, scene.Observe(Now, by, (939, 2), 939, true, true));
        Assert.Equal(DiademArrival.Result.TimedOut, scene.Observe(Now + DiademSafety.Bound, by, (939, 2), 939, true, true));
    }

    [Fact]
    public void A_scene_right_after_entering_the_Diadem_is_waited_out()
        => Assert.Equal(DiademSafety.Verdict.Wait, DiademSafety.Classify(inside: true, alive: true, loggingOut: false,
            busy: true, Now, waitingSince: null));

    [Fact]
    public void A_scene_that_outlasts_the_bound_stops_the_run()
        => Assert.Equal(DiademSafety.Verdict.Stop, DiademSafety.Classify(true, true, false, busy: true,
            Now, waitingSince: Now - DiademSafety.Bound));

    [Fact]
    public void A_scene_still_inside_the_bound_keeps_waiting()
        => Assert.Equal(DiademSafety.Verdict.Wait, DiademSafety.Classify(true, true, false, busy: true,
            Now, waitingSince: Now - DiademSafety.Bound + TimeSpan.FromSeconds(1)));

    // A hosted trip gets no tick during a scene: it only sees the scene's own frames.
    [Fact]
    public void One_unbroken_scene_holds_a_hosted_trip_for_no_longer_than_the_bound()
    {
        var scene = new SceneWait();
        for (var s = 0; s < 60; s++) Assert.False(scene.TooLong(Now.AddSeconds(s)));
        Assert.True(scene.TooLong(Now.AddSeconds(60)));
    }

    [Fact]
    public void A_frame_without_a_scene_starts_the_wait_again()
    {
        // The swings at a node: many short scenes, longer together than one may be.
        var scene = new SceneWait();
        for (var s = 0; s < 300; s++)
        {
            if (s % 5 == 4) scene.Over();
            else Assert.False(scene.TooLong(Now.AddSeconds(s)));
        }
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void Leaving_the_Diadem_dying_or_logging_out_stops_at_once(bool inside, bool alive, bool loggingOut)
    {
        Assert.Equal(DiademSafety.Verdict.Stop, DiademSafety.Classify(inside, alive, loggingOut, busy: false, Now, null));
        Assert.Equal(DiademSafety.Verdict.Stop, DiademSafety.Classify(inside, alive, loggingOut, busy: true, Now, null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Gathering_starts_inside_the_Diadem_even_while_its_opening_scene_plays(bool scene)
        => Assert.True(DiademSafety.MayStart(inside: true, alive: true, loggingOut: false, busy: scene));

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void Gathering_does_not_start_outside_the_Diadem_dead_or_logging_out(bool inside, bool alive, bool loggingOut)
    {
        Assert.False(DiademSafety.MayStart(inside, alive, loggingOut, busy: false));
        Assert.False(DiademSafety.MayStart(inside, alive, loggingOut, busy: true));
    }

    [Fact]
    public void A_clear_frame_inside_the_Diadem_goes_on()
        => Assert.Equal(DiademSafety.Verdict.Go, DiademSafety.Classify(true, true, false, busy: false, Now, Now));
}
