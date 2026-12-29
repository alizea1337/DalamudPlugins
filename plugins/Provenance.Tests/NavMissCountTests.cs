using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;
using static Provenance.Tests.LedgeCases;

namespace Provenance.Tests;

/// <summary>The misses of a trip belong to the trip as its activity asked for it.</summary>
public class NavMissCountTests
{
    /// <summary>One jump, a new one each time, that comes down on the wrong floor.</summary>
    internal static void MissOnce(TripDriver driver, double from)
    {
        driver.Planned(Over(Jump with { Id = 100 + (uint)from }), from);
        Leave(driver.Trip!, from: from);
        driver.Tick(new NavWorld(Feet(from + 1, WrongFloor), Zone));
        driver.Tick(new NavWorld(Feet(from + 1.05, WrongFloor), Zone));
    }

    [Theory]
    [InlineData(true)] // Travel asks again for the same goal
    [InlineData(false)] // an activity asks anew
    public void Three_misses_end_the_trip_however_often_travel_asks_again(bool sameAsk)
    {
        var driver = new TripDriver();
        var request = new TripRequest(RunUp, Goal, 1, false, true, false, false, false);
        var misses = new TripMisses();
        driver.Go(request, Zone, 0, misses: misses);
        MissOnce(driver, 0);
        MissOnce(driver, 2);
        // Something passing ends that walk (the map still being built).
        driver.Stop(new NavFailure("Not now.", Retryable: true), 4);
        driver.Go(request, Zone, 4, misses: sameAsk ? misses : new());
        MissOnce(driver, 4);
        Assert.Equal(!sameAsk, driver.Busy);
        if (!sameAsk) return;
        Assert.Equal((false, false), (driver.Failure!.Retryable, driver.Failure.MapAnswer));
        Assert.Contains("Came down away from the landing spot", driver.Failure.Text);
        // Travel gives up on that instead of trying its own ways to get unstuck.
        Assert.Equal(NavEndStep.GiveUp, NavEndRule.After(driver.Failure, false, canTeleport: true, unsticking: false, triedLaunch: false));
    }

    [Fact]
    public void A_trip_under_way_that_a_new_ask_takes_over_counts_for_that_ask()
    {
        var driver = new TripDriver();
        var request = new TripRequest(RunUp, Goal, 1, false, true, false, false, false);
        driver.Go(request, Zone, 0, misses: new());
        MissOnce(driver, 0);
        var asked = new TripMisses();
        Assert.Equal(GoResult.Same, driver.Go(request, Zone, 1.1, misses: asked).Result);
        Assert.Same(asked, driver.Trip!.Misses);
    }

    [Theory]
    [InlineData(4, true)] // an enemy that moved on
    [InlineData(30, false)] // somewhere else
    public void A_goal_that_moves_while_the_new_way_is_worked_out_keeps_the_count_and_what_is_left_out(float moved, bool same)
    {
        var driver = new TripDriver();
        var request = new TripRequest(RunUp, Goal, 1, false, true, false, false, false);
        driver.Go(request, Zone, 0);
        MissOnce(driver, 0);
        var next = request with { From = WrongFloor, To = Goal + moved * Vector3.UnitX };
        Assert.Equal(GoResult.Started, driver.Go(next, Zone, 1.1).Result);
        Assert.Equal(same ? 1 : 0, driver.Trip!.Misses.Seen);
        Assert.Equal(same, driver.Trip.Misses.LeftOut.Links(default)?.Contains(100) == true);
    }
}
