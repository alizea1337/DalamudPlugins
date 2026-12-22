using System;
using System.Numerics;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>The rules behind Provenance's IPC for navigation (<c>Provenance.Nav.*</c>) and run control (<c>Provenance.Run.*</c>).</summary>
public class OtherPluginCallsTests
{
    // ------------------------------------------------------------------ Provenance.Nav: the arguments

    [Fact]
    public void An_ordinary_spot_is_a_valid_goal()
    {
        Assert.True(NavTripRequest.ValidSpot(new Vector3(120.5f, -3f, -861f)));
    }

    [Theory]
    [InlineData(float.NaN, 0f, 0f)]
    [InlineData(0f, float.PositiveInfinity, 0f)]
    [InlineData(0f, 0f, float.NegativeInfinity)]
    [InlineData(NavTripRequest.MaxCoordinate + 1, 0f, 0f)]
    [InlineData(0f, 0f, -NavTripRequest.MaxCoordinate - 1)]
    public void A_spot_that_is_not_a_number_or_far_outside_any_zone_is_refused(float x, float y, float z)
    {
        Assert.False(NavTripRequest.ValidSpot(new Vector3(x, y, z)));
    }

    [Fact]
    public void Zone_zero_is_refused()
    {
        Assert.False(NavTripRequest.ValidZone(0));
        Assert.True(NavTripRequest.ValidZone(132));
    }

    // ------------------------------------------------------------------ Provenance.Nav: who may start a trip

    [Fact]
    public void A_trip_starts_when_nothing_else_is_under_way()
    {
        Assert.True(NavTripRequest.Accepts(new NavTripView(OtherActivity: false, Holder: null, LoggedIn: true), "Concord"));
    }

    [Fact]
    public void A_trip_is_refused_without_a_requester_name()
    {
        Assert.False(NavTripRequest.Accepts(new NavTripView(false, null, true), ""));
    }

    [Fact]
    public void A_trip_is_refused_while_a_run_of_provenance_is_under_way()
    {
        Assert.False(NavTripRequest.Accepts(new NavTripView(OtherActivity: true, Holder: null, LoggedIn: true), "Concord"));
    }

    [Fact]
    public void A_trip_is_refused_while_another_plugin_s_trip_is_under_way()
    {
        Assert.False(NavTripRequest.Accepts(new NavTripView(false, Holder: "Vanguard", LoggedIn: true), "Concord"));
    }

    [Fact]
    public void The_plugin_whose_trip_is_under_way_may_hand_it_a_new_goal()
    {
        Assert.True(NavTripRequest.Accepts(new NavTripView(false, Holder: "Concord", LoggedIn: true), "Concord"));
    }

    [Fact]
    public void A_trip_is_refused_while_logged_out()
    {
        Assert.False(NavTripRequest.Accepts(new NavTripView(false, null, LoggedIn: false), "Concord"));
    }

    // ------------------------------------------------------------------ Provenance.Nav.StopMine: only the caller's own trip

    [Fact]
    public void A_plugin_may_stop_its_own_trip()
    {
        Assert.True(NavTripRequest.MayStop(holder: "Undercut", "Undercut"));
    }

    [Fact]
    public void A_plugin_never_stops_another_plugin_s_trip()
    {
        // Undercut's trip ended and Concord's began before Undercut's next poll: Concord's trip goes on.
        Assert.False(NavTripRequest.MayStop(holder: "Concord", "Undercut"));
    }

    [Fact]
    public void There_is_nothing_to_stop_when_no_trip_is_under_way_or_no_requester_is_named()
    {
        Assert.False(NavTripRequest.MayStop(holder: null, "Undercut"));
        Assert.False(NavTripRequest.MayStop(holder: null, ""));
    }

    // ------------------------------------------------------------------ Provenance.Nav.State

    [Theory]
    [InlineData(NavTripState.Idle, "anything", "idle")]
    [InlineData(NavTripState.Planning, "", "planning")]
    [InlineData(NavTripState.Moving, "Teleporting to Limsa", "moving")]
    [InlineData(NavTripState.Arrived, "", "arrived")]
    [InlineData(NavTripState.Failed, "In combat.", "failed: In combat.")]
    [InlineData(NavTripState.Failed, "", "failed")]
    public void The_state_is_a_fixed_word_and_only_a_failure_carries_its_reason(NavTripState state, string detail, string expected)
    {
        Assert.Equal(expected, NavTripStatus.Text(state, detail));
    }

    [Fact]
    public void A_reason_over_several_lines_comes_on_one_line()
    {
        Assert.Equal("failed: No path. Try again.", NavTripStatus.Text(NavTripState.Failed, "No path.\nTry again."));
    }

    // ------------------------------------------------------------------ Provenance.Nav: a refused start in the chat

    [Fact]
    public void A_refusal_repeated_within_ten_seconds_is_said_once()
    {
        var notice = new RefusalNotice();
        var start = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(notice.Say("Concord", "Log in first.", start));
        Assert.False(notice.Say("Concord", "Log in first.", start.AddSeconds(5)));
        // Asked again all the while: said again ten seconds after it was last said, not after it was last asked.
        Assert.True(notice.Say("Concord", "Log in first.", start.AddSeconds(10)));
    }

    [Fact]
    public void Another_reason_or_another_plugin_is_said_at_once()
    {
        var notice = new RefusalNotice();
        var start = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(notice.Say("Concord", "Log in first.", start));
        Assert.True(notice.Say("Concord", "The character can't be moved.", start.AddSeconds(1)));
        Assert.True(notice.Say("Vanguard", "Log in first.", start.AddSeconds(1)));
        // Two plugins that ask by turns every frame are each said once.
        Assert.False(notice.Say("Concord", "Log in first.", start.AddSeconds(2)));
        Assert.False(notice.Say("Vanguard", "Log in first.", start.AddSeconds(2)));
    }

    [Fact]
    public void After_a_trip_that_started_a_refusal_is_said_at_once()
    {
        var notice = new RefusalNotice();
        var start = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(notice.Say("Concord", "Log in first.", start));
        notice.Forget();
        Assert.True(notice.Say("Concord", "Log in first.", start.AddSeconds(1)));
    }

    // ------------------------------------------------------------------ Provenance.Run: pause, resume, stop

    private static RunView Working(bool canPause = true) => new(Active: true, Working: true, Paused: false, Pausing: false, CanPause: canPause, PausedBy: null);

    [Fact]
    public void A_working_run_that_can_pause_is_paused_on_request()
    {
        Assert.True(RunRequests.Accepts(RunAsk.Pause, Working(), "Concord"));
    }

    [Fact]
    public void A_run_that_cannot_pause_is_not_stopped_instead_the_request_is_refused()
    {
        Assert.False(RunRequests.Accepts(RunAsk.Pause, Working(canPause: false), "Concord"));
    }

    [Fact]
    public void Nothing_to_pause_resume_or_stop_when_no_run_is_under_way()
    {
        var idle = new RunView(false, false, false, false, false, null);
        Assert.False(RunRequests.Accepts(RunAsk.Pause, idle, "Concord"));
        Assert.False(RunRequests.Accepts(RunAsk.Resume, idle, "Concord"));
        Assert.False(RunRequests.Accepts(RunAsk.Stop, idle, "Concord"));
    }

    [Fact]
    public void Every_request_needs_a_requester_name()
    {
        Assert.False(RunRequests.Accepts(RunAsk.Pause, Working(), ""));
        Assert.False(RunRequests.Accepts(RunAsk.Stop, Working(), ""));
    }

    [Fact]
    public void A_run_already_paused_is_not_paused_again()
    {
        Assert.False(RunRequests.Accepts(RunAsk.Pause, new RunView(true, false, true, false, true, null), "Concord"));
        Assert.False(RunRequests.Accepts(RunAsk.Pause, Working() with { PausedBy = "Vanguard" }, "Concord"));
    }

    [Fact]
    public void A_run_still_finishing_a_pause_someone_else_asked_for_is_not_claimed()
    {
        // The player pressed Pause during a craft: it still works until the craft is done.
        Assert.False(RunRequests.Accepts(RunAsk.Pause, Working() with { Pausing = true }, "Concord"));
    }

    [Fact]
    public void A_run_not_working_on_its_own_is_not_paused()
    {
        // An order run waiting out a duty or a knock-out.
        Assert.False(RunRequests.Accepts(RunAsk.Pause, Working() with { Working = false }, "Concord"));
    }

    [Fact]
    public void Only_the_plugin_that_paused_the_run_may_resume_it()
    {
        var paused = new RunView(true, false, true, false, true, PausedBy: "Concord");
        Assert.True(RunRequests.Accepts(RunAsk.Resume, paused, "Concord"));
        Assert.False(RunRequests.Accepts(RunAsk.Resume, paused, "Vanguard"));
    }

    [Fact]
    public void A_pause_the_player_made_is_never_resumed_by_another_plugin()
    {
        Assert.False(RunRequests.Accepts(RunAsk.Resume, new RunView(true, false, true, false, true, PausedBy: null), "Concord"));
    }

    [Fact]
    public void Any_run_under_way_may_be_stopped()
    {
        Assert.True(RunRequests.Accepts(RunAsk.Stop, new RunView(true, false, true, false, false, null), "Concord"));
    }

    // ------------------------------------------------------------------ who paused the run

    [Fact]
    public void The_pause_is_held_for_its_requester_while_the_run_pauses_and_stays_paused()
    {
        var run = new object();
        var claim = new RunPauseClaim();
        claim.Paused(run, "Concord");
        claim.Observe(run, active: true, paused: false, pausing: true); // still finishing the craft
        claim.Observe(run, active: true, paused: true, pausing: false);
        Assert.Equal("Concord", claim.ByFor(run));
    }

    [Fact]
    public void The_pause_is_forgotten_once_the_player_resumes_the_run()
    {
        var run = new object();
        var claim = new RunPauseClaim();
        claim.Paused(run, "Concord");
        claim.Observe(run, active: true, paused: true, pausing: false);
        claim.Observe(run, active: true, paused: false, pausing: false);
        Assert.Null(claim.ByFor(run));
        // A pause the player makes after that isn't the plugin's.
        claim.Observe(run, active: true, paused: true, pausing: false);
        Assert.Null(claim.ByFor(run));
    }

    [Fact]
    public void The_pause_is_forgotten_when_the_player_resumes_before_it_finished()
    {
        var run = new object();
        var claim = new RunPauseClaim();
        claim.Paused(run, "Concord");
        claim.Observe(run, active: true, paused: false, pausing: true);
        claim.Observe(run, active: true, paused: false, pausing: false);
        Assert.Null(claim.ByFor(run));
    }

    [Fact]
    public void The_pause_is_forgotten_once_the_run_ends_or_another_starts()
    {
        var run = new object();
        var claim = new RunPauseClaim();
        claim.Paused(run, "Concord");
        claim.Observe(run, active: false, paused: false, pausing: false);
        Assert.Null(claim.ByFor(run));

        claim.Paused(run, "Concord");
        var other = new object();
        claim.Observe(other, active: true, paused: true, pausing: false);
        Assert.Null(claim.ByFor(other));
        Assert.Null(claim.ByFor(run));
    }

    // ------------------------------------------------------------------ Provenance.Run.Current

    [Theory]
    [InlineData(null, false, "", "idle")]
    [InlineData("cosmic", false, "Gathering", "running cosmic: Gathering")]
    [InlineData("run", true, "Paused by Concord.", "paused run: Paused by Concord.")]
    [InlineData("quests", false, "", "running quests")]
    public void The_current_run_is_its_state_word_and_short_name_then_what_it_does(string? name, bool paused, string detail, string expected)
    {
        Assert.Equal(expected, RunRequests.CurrentText(name, paused, detail));
    }
}
