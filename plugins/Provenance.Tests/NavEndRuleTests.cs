using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public sealed class NavEndRuleTests
{
    [Fact]
    public void OnlyAnExhaustedLaunchGetsOneAlternateTakeOffPoint()
    {
        static NavEndStep Next(NavFailure failure, bool tried = false) =>
            NavEndRule.After(failure, false, true, false, tried);
        var refused = new NavFailure("launch", TakeOffRefused: true);
        Assert.Equal(NavEndStep.OtherLaunch, Next(refused));
        Assert.Equal(NavEndStep.GiveUp, Next(refused, true));
        Assert.Equal(NavEndStep.StoppedByPlayer, Next(refused with { ByPlayer = true }));
        Assert.Equal(NavEndStep.AskAgain, Next(new("unknown footing", Retryable: true)));
        Assert.Equal(NavEndStep.GiveUp, Next(new("mount")));
        Assert.Equal(NavEndStep.GiveUp, Next(new("deadline")));
        Assert.Equal(NavEndStep.LandNearby, Next(new("landing", LandingRefused: true)));
    }

    [Fact]
    public void A_hunt_told_by_the_map_there_is_no_way_to_its_spawn_area_gives_up_at_once()
    {
        // 0.37.0 report, Mists biast: "No way there: the flight lands 49 yalms from it ..." walked the whole unsticking ladder
        // (the same plan again, a jump and 6 yalms back, a 12-yalm side-step, a 100-gil teleport) at every spawn area.
        Assert.Equal(NavEndStep.GiveUp, NavEndRule.After(byPlayer: false, retryable: false, mapAnswer: true, giveUpOnMapAnswer: true, canTeleport: true));
    }

    [Fact]
    public void Another_trip_told_the_same_starts_over_from_the_zones_aetheryte_once_without_walking_to_and_fro()
    {
        Assert.Equal(NavEndStep.TeleportAndAskAgain, NavEndRule.After(false, false, mapAnswer: true, giveUpOnMapAnswer: false, canTeleport: true));
        // The same answer after the teleport (or with no aetheryte to start from): that is the answer.
        Assert.Equal(NavEndStep.GiveUp, NavEndRule.After(false, false, mapAnswer: true, giveUpOnMapAnswer: false, canTeleport: false));
    }

    [Fact]
    public void A_start_from_the_zones_aetheryte_the_game_only_holds_back_gives_the_spot_up_for_now()
    {
        static NavEndStep Next(NavFailure failure, bool giveUpOnMapAnswer = false, bool canTeleport = false, bool bareSpotOnFoot = false)
            => NavEndRule.After(failure, giveUpOnMapAnswer, canTeleport, false, false, bareSpotOnFoot, teleportHeld: true);
        var noWay = new NavFailure("no way", MapAnswer: true);
        // The game still asks its ticket question about another teleport: once it is answered, the spot may be reached after all.
        Assert.Equal(NavEndStep.GiveUpForNow, Next(noWay));
        // The teleport wouldn't have been taken anyway: a caller with other places, a bare spot off the ground, a failure that isn't the map's.
        Assert.Equal(NavEndStep.GiveUp, Next(noWay, giveUpOnMapAnswer: true));
        Assert.Equal(NavEndStep.GiveUp, Next(noWay with { GoalOffGround = true }, bareSpotOnFoot: true));
        Assert.Equal(NavEndStep.GiveUp, Next(new("mount")));
        Assert.Equal(NavEndStep.StoppedByPlayer, Next(noWay with { ByPlayer = true }));
    }

    [Fact]
    public void Where_only_a_link_leads_away_a_link_that_failed_leaves_the_start_from_the_zones_aetheryte()
    {
        // A Sahagin ship: the lever back to the nursery didn't work, the deck has no other way off it and refuses the take-off.
        static NavEndStep Next(NavFailure failure, bool onlyByLink = true, bool canTeleport = true, bool held = false)
            => NavEndRule.After(failure, false, canTeleport, false, false, teleportHeld: held, onlyByLink: onlyByLink);
        var lost = new NavFailure("the lever opened nothing") { LinkFailed = true };
        Assert.Equal(NavEndStep.TeleportAndAskAgain, Next(lost));
        Assert.Equal(NavEndStep.GiveUp, Next(lost, canTeleport: false));
        Assert.Equal(NavEndStep.GiveUpForNow, Next(lost, canTeleport: false, held: true));
        // Anywhere else, or for another reason (a knock-out, other steering), nothing is paid for it.
        Assert.Equal(NavEndStep.GiveUp, Next(lost, onlyByLink: false));
        Assert.Equal(NavEndStep.GiveUp, Next(new("knocked out")));
        Assert.Equal(NavEndStep.StoppedByPlayer, Next(lost with { ByPlayer = true }));
        Assert.Equal(NavEndStep.AskAgain, Next(lost with { Retryable = true }));
    }

    [Fact]
    public void Given_up_where_only_the_price_kept_the_trip_from_starting_over_the_message_may_say_so()
    {
        var lost = new NavFailure("the lever opened nothing") { LinkFailed = true };
        var noWay = new NavFailure("no way", MapAnswer: true);
        Assert.True(NavEndRule.WouldStartOver(noWay, bareSpotOnFoot: false, onlyByLink: false));
        Assert.True(NavEndRule.WouldStartOver(lost, bareSpotOnFoot: false, onlyByLink: true));
        // No start would have been tried for these.
        Assert.False(NavEndRule.WouldStartOver(lost, bareSpotOnFoot: false, onlyByLink: false));
        Assert.False(NavEndRule.WouldStartOver(new("knocked out"), bareSpotOnFoot: false, onlyByLink: true));
        Assert.False(NavEndRule.WouldStartOver(noWay with { GoalOffGround = true }, bareSpotOnFoot: true, onlyByLink: false));
    }

    [Fact]
    public void No_way_to_a_height_that_may_be_wrong_is_asked_again_without_it_before_anything_else()
    {
        static NavEndStep Next(NavFailure failure, bool heightInDoubt, bool unsticking = false)
            => NavEndRule.After(failure, false, true, unsticking, false, heightInDoubt: heightInDoubt);
        var noWay = new NavFailure("no way", MapAnswer: true);
        Assert.Equal(NavEndStep.AskWithoutHeight, Next(noWay, heightInDoubt: true));
        Assert.Equal(NavEndStep.TeleportAndAskAgain, Next(noWay, heightInDoubt: false));
        // Also in the middle of the unsticking, whose last step is a paid teleport.
        Assert.Equal(NavEndStep.AskWithoutHeight, Next(noWay, heightInDoubt: true, unsticking: true));
        // A stop on the way, a refused take-off or landing, a passing refusal and the player's stop say nothing about the height.
        Assert.Equal(NavEndStep.Unstick, Next(new("stuck", NoHeadway: true), heightInDoubt: true));
        Assert.Equal(NavEndStep.GiveUp, Next(new("mount"), heightInDoubt: true));
        Assert.Equal(NavEndStep.OtherLaunch, Next(new("launch", TakeOffRefused: true), heightInDoubt: true));
        Assert.Equal(NavEndStep.LandNearby, Next(new("landing", LandingRefused: true), heightInDoubt: true));
        Assert.Equal(NavEndStep.AskAgain, Next(new("still being built", Retryable: true), heightInDoubt: true));
        Assert.Equal(NavEndStep.StoppedByPlayer, Next(noWay with { ByPlayer = true }, heightInDoubt: true));
    }

    [Fact]
    public void A_bare_spot_off_the_ground_is_given_up_on_foot_without_paying_for_the_same_answer()
    {
        // Another plugin's trip to a spot with nothing standing there: no ground near it, and no flying to reach it by.
        static NavEndStep Next(bool offGround, bool bareSpotOnFoot, bool unsticking = false)
            => NavEndRule.After(new NavFailure("no ground near it", MapAnswer: true) { GoalOffGround = offGround }, false, true, unsticking, false, bareSpotOnFoot);
        Assert.Equal(NavEndStep.GiveUp, Next(offGround: true, bareSpotOnFoot: true));
        // Neither would the unsticking's own teleport help it.
        Assert.Equal(NavEndStep.GiveUp, Next(offGround: true, bareSpotOnFoot: true, unsticking: true));
        // One with ground that isn't joined to the way from here, one that may be flown to, and an NPC: the aetheryte may still help.
        Assert.Equal(NavEndStep.TeleportAndAskAgain, Next(offGround: false, bareSpotOnFoot: true));
        Assert.Equal(NavEndStep.TeleportAndAskAgain, Next(offGround: true, bareSpotOnFoot: false));
        // A passing failure is still asked again.
        Assert.Equal(NavEndStep.AskAgain, NavEndRule.After(new NavFailure("still being built", Retryable: true) { GoalOffGround = true }, false, true, false, false, true));
    }

    [Fact]
    public void A_trip_that_stopped_on_the_way_without_a_map_answer_still_gets_the_usual_unsticking()
    {
        Assert.Equal(NavEndStep.Unstick, NavEndRule.After(false, retryable: false, mapAnswer: false, giveUpOnMapAnswer: true, canTeleport: true, noHeadway: true));
    }

    [Fact]
    public void A_terminal_failure_unrelated_to_progress_never_jumps_even_after_a_step_aside()
    {
        Assert.Equal(NavEndStep.GiveUp, NavEndRule.After(false, false, false, false, true, steppedAside: true, noHeadway: false));
        Assert.Equal(NavEndStep.GiveUp, NavEndRule.After(false, false, false, false, true, unsticking: true, noHeadway: false));
    }

    [Fact]
    public void A_stop_after_the_trip_stepped_aside_and_planned_again_skips_finding_another_way()
    {
        // The trip's own guard already stepped aside and worked out a new way: the ladder's first step ("finding another way")
        // would only ask the same again, so it starts at the jump and the step back.
        Assert.Equal(NavEndStep.UnstickPastNewWay, NavEndRule.After(false, false, mapAnswer: false, giveUpOnMapAnswer: false, canTeleport: true, steppedAside: true, noHeadway: true));
        // Once the unsticking has begun, it goes on step by step as before.
        Assert.Equal(NavEndStep.Unstick, NavEndRule.After(false, false, mapAnswer: false, giveUpOnMapAnswer: false, canTeleport: true, unsticking: true, steppedAside: true, noHeadway: true));
        // A map answer is still the map's answer, stepped aside or not.
        Assert.Equal(NavEndStep.TeleportAndAskAgain, NavEndRule.After(false, false, mapAnswer: true, giveUpOnMapAnswer: false, canTeleport: true, steppedAside: true));
    }

    [Fact]
    public void A_map_answer_after_getting_stuck_on_the_way_goes_on_with_the_unsticking_begun()
    {
        Assert.Equal(NavEndStep.Unstick, NavEndRule.After(false, false, mapAnswer: true, giveUpOnMapAnswer: true, canTeleport: true, unsticking: true));
    }

    [Fact]
    public void A_passing_failure_is_asked_again_and_the_players_stop_ends_the_trip()
    {
        Assert.Equal(NavEndStep.AskAgain, NavEndRule.After(false, retryable: true, mapAnswer: false, giveUpOnMapAnswer: true, canTeleport: true));
        Assert.Equal(NavEndStep.StoppedByPlayer, NavEndRule.After(byPlayer: true, retryable: false, mapAnswer: true, giveUpOnMapAnswer: true, canTeleport: true));
    }
}
