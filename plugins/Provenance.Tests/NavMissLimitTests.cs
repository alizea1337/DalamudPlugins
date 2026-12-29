using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;
using static Provenance.Tests.LedgeCases;

namespace Provenance.Tests;

/// <summary>What counts as a miss, and what ends a trip that goes on missing.</summary>
public class NavMissLimitTests
{
    [Theory]
    [MemberData(nameof(Stages), MemberType = typeof(LedgeCases))]
    public void Only_a_miss_that_was_seen_counts(Stage stage, LinkKind kind, bool mounted)
    {
        var (driver, link) = Under(stage, kind, mounted);
        GoWrong(driver, link, stage, mounted);
        Assert.Equal(WasSeen(stage, kind) ? 1 : 0, driver.Trip!.Misses.Seen);
    }

    [Fact]
    public void A_mount_that_never_comes_off_ends_the_trip_whatever_ledge_the_new_way_takes()
    {
        var driver = new TripDriver();
        driver.Go(new TripRequest(RunUp, Goal, 1, false, true, true, false, false), Zone, 0);
        uint id = 100;
        driver.Planned(Over(Jump with { Id = id }), 0);
        for (var t = 0.0; driver.Busy; t += .1)
        {
            Assert.True(t < 40);
            var order = driver.Tick(new NavWorld(Feet(t, RunUp) with { Mounted = true }, Zone));
            Assert.False(order.Move);
            // Always another ledge, each as good as the last.
            if (order.Plan != null) driver.Planned(Over(Jump with { Id = ++id }), t);
        }
        Assert.Equal(103u, id);
        Assert.False(driver.Failure!.Retryable);
        Assert.StartsWith("Couldn't get off the mount for the ledge.", driver.Failure.Text);
    }

    [Fact]
    public void Take_offs_that_came_to_nothing_count_on_when_travel_asks_again()
    {
        var misses = new TripMisses();
        for (var ask = 1; ask <= 4; ask++)
        {
            var (driver, link) = Under(Stage.Refused, LinkKind.Jump, mounted: false);
            link = link with { Id = link.Id + (uint)ask };
            driver.Trip!.Misses = misses;
            driver.Trip.Planned(Over(link), 0);
            GoWrong(driver, link, Stage.Refused, mounted: false);
            Assert.Equal(ask == 4, driver.Trip.Over);
        }
    }

    [Fact]
    public void The_third_miss_ends_the_trip_with_what_happened_and_why_it_stops()
    {
        var driver = new TripDriver();
        driver.Go(new TripRequest(RunUp, Goal, 1, false, true, false, false, false), Zone, 0);
        for (var miss = 0; miss < 3; miss++) NavMissCountTests.MissOnce(driver, miss * 2);
        Assert.Equal("Came down away from the landing spot at 0, 0, 4. That was the third jump, drop or ledge missed on this trip, so it stopped.", driver.Failure!.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the second half of it in a trip Travel asked for anew
    public void A_minute_of_recovering_in_all_ends_the_trip_planning_included(bool askedAgain)
    {
        var driver = new TripDriver();
        var request = new TripRequest(RunUp, Goal, 1, false, true, false, false, false);
        var misses = new TripMisses();
        driver.Go(request, Zone, 0, misses: misses);
        NavMissCountTests.MissOnce(driver, 0);
        double t = 1.1;
        void Wait(double until, bool talking = false)
        {
            for (; t < until && driver.Busy; t += .1) driver.Tick(new NavWorld(Feet(t, WrongFloor), Zone, Talking: talking));
        }
        Wait(31);
        Assert.True(driver.Busy);
        // Time the trip was held isn't spent on recovering, and neither is the walk on.
        Wait(51, talking: true);
        if (askedAgain)
        {
            driver.Stop(new NavFailure("Not now.", Retryable: true), t);
            driver.Go(request with { From = WrongFloor }, Zone, t, misses: misses);
        }
        else
        {
            driver.Planned(Walk(WrongFloor), t);
            for (var walked = 0; walked < 10; walked++, t += .1) driver.Tick(new NavWorld(Feet(t, WrongFloor + walked * .5f * Vector3.UnitZ), Zone));
            NavMissCountTests.MissOnce(driver, t);
            t += 1.1;
        }
        var again = t;
        Wait(t + 40);
        Assert.False(driver.Busy);
        Assert.InRange(t - again, 28, 32);
        Assert.False(driver.Failure!.Retryable);
        Assert.Contains("took over a minute", driver.Failure.Text);
    }

    /// <summary>A walk to an edge two yalms high and on below it, just gone over it.</summary>
    private static TripDriver AtAWalkOff(TripMisses? misses = null)
    {
        var driver = new TripDriver();
        driver.Go(new TripRequest(Vector3.Zero, Goal, 1, false, true, false, false, false), Zone, 0, misses: misses);
        driver.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, new(0, 0, 10), new(0, -2, 11.5f), new(0, -2, 40)], Drop: 1)], false, "", null), 0);
        for (var i = 0; i <= 20; i++) driver.Tick(new NavWorld(Feet(i / 12d, i * .5f * Vector3.UnitZ), Zone));
        driver.Tick(new NavWorld(Feet(1.75, new Vector3(0, -.1f, 10.4f)), Zone));
        return driver;
    }

    [Fact]
    public void The_minute_runs_after_a_missed_walk_off_too()
    {
        // Fifty seconds went on the ledges before.
        var misses = new TripMisses { Recovering = true };
        misses.Passed(50);
        misses.Recovering = false;
        var driver = AtAWalkOff(misses);
        driver.Tick(new NavWorld(Feet(1.9, new Vector3(0, -1, 11), 4), Zone));
        var t = 2.2;
        for (; driver.Busy && t < 40; t += .1) driver.Tick(new NavWorld(Feet(t, new Vector3(0, -6, 12)), Zone));
        Assert.InRange(t, 12, 12.6);
        Assert.Contains("took over a minute", driver.Failure!.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a window holds it at the edge
    public void A_walk_off_never_gone_over_is_a_miss_unless_a_window_was_open(bool occupied)
    {
        var driver = AtAWalkOff();
        var trip = driver.Trip!;
        for (var t = 1.8; t < 5 && trip.Phase == TripPhase.Walk; t += .1) driver.Tick(new NavWorld(Feet(t, new Vector3(0, 0, 10.4f)) with { Busy = occupied }, Zone));
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(occupied ? (0, 1) : (1, 0), (trip.Misses.Seen, trip.Misses.Unseen));
        Assert.Equal(!occupied, trip.Misses.LeftOut.Has(null, new(0, 0, 10), default));
        // The player reads it, as for a jump.
        Assert.Equal("The character did not leave the ledge.", trip.Note);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a window holds it at the edge
    public void A_drop_walked_against_in_vain_is_a_miss_unless_a_window_was_open(bool occupied)
    {
        var trip = Started(Drop);
        trip.Tick(Feet(0, RunUp));
        for (var t = .2; t < 2 && !trip.Tick(Feet(t, Vector3.Zero) with { Busy = occupied && t > .3 }).Replan; t += .1) { }
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(occupied ? 0 : 1, trip.Misses.Seen);
    }
}
