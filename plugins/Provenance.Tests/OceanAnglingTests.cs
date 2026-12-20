using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

public class OceanAnglingTests
{
    private const uint Krill = 29715;
    private static readonly FishInfo Fish = MissionCatch.AnyFishInfo(Krill) with
    {
        ItemId = 29773, Ocean = true, Tug = Tug.Strong, HookSet = HookSet.Powerful, BiteSeconds = (4, 8),
    };

    private static CatchRequest Request(FishInfo target, params FishInfo[] others) => new(target, target.Bait,
        others, id => Array.Find(others, x => x.ItemId == id), new HashSet<uint> { 269, 27523, FishingIds.Mooch, FishingIds.MoochII },
        1000, Array.Empty<(uint, int)>());

    private static RodSnapshot Bite(Tug tug, int gp) => new()
    {
        Phase = RodPhase.Bite, Cast = new RodCast(CastContext.Tackle(false)), SinceCast = 6, Tug = tug,
        Gp = gp, MaxGp = 1000, Ready = _ => true, Left = 1,
    };

    [Theory]
    [InlineData(700, 27523)]
    [InlineData(699, 269)]
    [InlineData(399, 296)]
    public void A_current_scores_a_matching_bite_with_the_best_affordable_hook(int gp, uint action)
    {
        var ocean = new OceanAngling(collection: false, spectral: true, scoreTug: Tug.Strong);
        var request = Request(Fish);
        Assert.Equal(CatchProblemKind.Ocean, CatchPlanner.Plan(request).Problem?.Kind);
        var plan = ocean.Plan(request);
        Assert.Null(plan.Problem);
        Assert.Equal(new RodMove(RodMoveKind.Hook, action, Fish.ItemId), ocean.Next(plan, Bite(Tug.Strong, gp)));
    }

    [Fact]
    public void OnlyTheRailWalksOwnMapExpiryRetriesTheSameStandEvenAfterTwoRelocations()
    {
        var expired = new NavFailure("The map is still being checked.", Retryable: true, MapRequest: 17);
        var early = OceanAngling.RailMapWait(TimeSpan.FromSeconds(6), 200);
        Assert.Equal(RailWalkEnd.RetryStand, OceanAngling.AfterRailWalk(17, expired, 2, early));
        var late = OceanAngling.RailMapWait(TimeSpan.FromSeconds(26), 200);
        Assert.Equal(0, late);
        Assert.Equal(RailWalkEnd.WaitUntilSetupEnds, OceanAngling.AfterRailWalk(17, expired, 2, late));
        Assert.Equal("Navigation to the ship's rail could not check its map in time: The map is still being checked.",
            OceanAngling.RailSetupFailure(expired.Text, waitingForNavigation: false));
        Assert.Equal(RailWalkEnd.RejectStand, OceanAngling.AfterRailWalk(18, expired, 0, late));
        Assert.Equal(RailWalkEnd.RejectStand, OceanAngling.AfterRailWalk(null, expired with { MapRequest = null }, 0, late));
        Assert.Equal(RailWalkEnd.Unreachable, OceanAngling.AfterRailWalk(17, expired with { Retryable = false }, 2, late));
        Assert.Equal(RailWalkEnd.StoppedByPlayer, OceanAngling.AfterRailWalk(17, new NavFailure("Stopped", ByPlayer: true), 2, late));
    }

    [Fact]
    public void A_rail_walk_that_ends_short_without_a_failure_tries_to_cast_where_it_stopped()
    {
        // 0.52.1 report: the last trip "Stopped 2.6 yalms short of the goal": the recorded stand lies past the deck's walkable edge.
        Assert.Equal(RailWalkEnd.TryHere, OceanAngling.AfterRailWalk(17, null, 0, 5, gap: 2.6f));
        Assert.Equal(RailWalkEnd.TryHere, OceanAngling.AfterRailWalk(17, null, 2, 0, gap: 4f));
        // No distance known, or further than a step from the rail: the stand is given up as before.
        Assert.Equal(RailWalkEnd.RejectStand, OceanAngling.AfterRailWalk(17, null, 0, 5));
        Assert.Equal(RailWalkEnd.RejectStand, OceanAngling.AfterRailWalk(17, null, 0, 5, gap: 4.1f));
    }

    [Theory]
    // Right after a stop change the director's clock can read the old stop's offset ("ticks down ... then jumps up"): a stop
    // seen opening has its full seven minutes, so the rod doesn't sit in "Waiting for the ship to move on".
    [InlineData(0, 5, true, 420u, 415)]
    [InlineData(45, 10, true, 420u, 410)]
    [InlineData(12, 200, true, 420u, 220)]
    [InlineData(0, 359, true, 420u, 61)]
    // The director's own reading stands when it is within a minute of the stop's clock, in the stop's last minute, when the
    // run joined mid-stop, or when the stop length or the clock can't be right.
    [InlineData(350, 10, true, 420u, 350)]
    [InlineData(380, 30, true, 420u, 380)]
    [InlineData(0, 360, true, 420u, 0)]
    [InlineData(25, 395, true, 420u, 25)]
    [InlineData(0, 5, false, 420u, 0)]
    [InlineData(0, 5, true, 100u, 0)]
    [InlineData(0, 5, true, 1000u, 0)]
    [InlineData(0, -1, true, 420u, 0)]
    public void The_stop_clock_stands_in_for_a_director_clock_still_on_the_last_stop(int director, double sinceOpened, bool sawOpen,
        uint length, int expected)
        => Assert.Equal(expected, OceanAngling.StopSecondsLeft(director, sinceOpened, sawOpen, length));

    [Fact]
    public void Score_catches_other_bites_and_keeps_its_GP_for_the_selected_fish()
    {
        var ocean = new OceanAngling(false, true, Tug.Strong);
        var plan = ocean.Plan(Request(Fish));
        var weaker = Bite(Tug.Weak, 900);
        Assert.Equal(FishingIds.Hook, ocean.Next(plan, weaker).Id);
        Assert.Equal(FishingIds.Hook, ocean.Next(plan, Bite(Tug.Strong, 900) with { SinceCast = 20 }).Id);
        Assert.Equal(RodMoveKind.Wait, ocean.Next(plan, weaker with { Phase = RodPhase.LineOut, SinceCast = 20 }).Kind);
        Assert.Equal(RodMoveKind.Rest, ocean.Next(plan, weaker with { LetGo = true, Ending = CatchEnd.Stopped }).Kind);
        var collecting = new OceanAngling(true, true, Tug.Strong);
        Assert.Equal(RodMoveKind.Rest, collecting.Next(plan, weaker).Kind);
    }

    [Fact]
    public void The_ships_window_applies_to_the_guide_target_and_its_intuition_and_mooch_fish()
    {
        var link = Fish with { ItemId = 12, Weather = new uint[] { 146 }, Tug = Tug.Weak };
        var predator = Fish with { ItemId = 13, Mooch = new uint[] { 12 }, Bait = 29714 };
        var target = Fish with { Weather = new uint[] { 146 }, Predators = new (uint, int)[] { (13, 1) } };
        var guide = new OceanAngling(true, true, Tug.Unknown);
        var plan = guide.Plan(Request(target, link, predator));
        Assert.False(plan.Window.Restricted);
        Assert.Empty(plan.PredatorWindows);
        var between = new RodSnapshot { Phase = RodPhase.Ready, Bait = 29714, BaitCount = _ => 1,
            Left = 1, LastCatch = 12, JustCaught = true, CanMooch = true, Ready = _ => true };
        Assert.Equal(new RodMove(RodMoveKind.Mooch, FishingIds.Mooch, 13), guide.Next(plan, between));
        var intuition = between with { CanMooch = false, Statuses = new Dictionary<uint, (double, int)> { [FishingIds.IntuitionStatus] = (45, 0) } };
        Assert.Equal(Krill, guide.Next(plan, intuition).Id);
        Assert.Equal(CatchEnd.NoBait, guide.Next(plan, intuition with { BaitCount = _ => 0 }).End);
    }

    [Fact]
    public void Score_saves_GP_for_the_current_and_can_repeat_a_known_valuable_catch()
    {
        var known = new HashSet<uint> { FishingIds.Chum, FishingIds.IdenticalCast, FishingIds.TripleHook, FishingIds.DoubleHook,
            FishingIds.ThaliaksFavor, FishingIds.PrizeCatch };
        var request = Request(Fish) with { Learned = known };
        var rod = new RodSnapshot { Phase = RodPhase.Ready, Bait = Krill, BaitCount = _ => 5, Ready = known.Contains,
            Gp = 800, MaxGp = 1000, Left = 1, JustCaught = true, LastCatch = Fish.ItemId, CanIdenticalCast = true };
        rod = rod with { Ready = id => id == FishingIds.Cast || known.Contains(id) };
        var normal = new OceanAngling(false, false, Tug.Unknown);
        Assert.Equal(RodMoveKind.Cast, normal.Next(normal.Plan(request), rod).Kind);
        var current = new OceanAngling(false, true, Tug.Strong);
        var plan = current.Plan(request);
        Assert.Equal(FishingIds.IdenticalCast, current.Next(plan, rod).Id);
        Assert.Equal(RodMoveKind.Cast, current.Next(plan, rod with { Gp = 690 }).Kind);
        Assert.Equal(FishingIds.PrizeCatch, current.Next(plan, rod with
        {
            Gp = 920, Statuses = new Dictionary<uint, (double, int)> { [FishingIds.IdenticalCastStatus] = (12, 0) },
        }).Id);
        Assert.Equal(FishingIds.Hook, current.Next(current.Plan(request with { UseBuffs = false }), Bite(Tug.Strong, 900)).Id);
    }

    [Theory]
    [InlineData(6, 200, 4)]
    [InlineData(6, 52, 2)]
    [InlineData(26, 200, 0)]
    [InlineData(3, 31, 0)]
    public void Rail_map_wait_after_bait_selection_leaves_time_to_plan_walk_face_and_cast(
        double setupSeconds, int secondsToDeparture, double mapSeconds)
        => Assert.Equal(mapSeconds, OceanAngling.RailMapWait(TimeSpan.FromSeconds(setupSeconds), secondsToDeparture));

    [Theory]
    [InlineData(0, true, true, RodPhase.Bite, OceanRodStep.Wait)]
    [InlineData(28, false, false, RodPhase.Idle, OceanRodStep.Wait)]
    [InlineData(30, true, false, RodPhase.Ready, OceanRodStep.Wait)]
    [InlineData(30, true, true, RodPhase.Bite, OceanRodStep.Fish)]
    [InlineData(31, false, false, RodPhase.Idle, OceanRodStep.Begin)]
    [InlineData(270, true, true, RodPhase.LineOut, OceanRodStep.ReelIn)]
    [InlineData(270, true, true, RodPhase.Bite, OceanRodStep.Fish)]
    [InlineData(270, true, true, RodPhase.Busy, OceanRodStep.Fish)]
    [InlineData(270, true, true, RodPhase.Ready, OceanRodStep.Begin)]
    [InlineData(270, true, false, RodPhase.Bite, OceanRodStep.Fish)]
    public void The_last_cast_can_land_and_a_change_of_water_replaces_the_old_preset(int secondsLeft, bool active,
        bool newPreset, RodPhase phase, OceanRodStep expected)
        => Assert.Equal(expected, OceanAngling.AtStop(secondsLeft, active, newPreset, phase));
}
