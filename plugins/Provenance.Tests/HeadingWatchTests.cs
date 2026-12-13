using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class HeadingWatchTests
{
    [Fact]
    public void Held_still_a_steady_rotation_is_no_turn()
    {
        var watch = new HeadingWatch();
        for (var i = 0; i < 100; i++) Assert.False(watch.Turned(1f + (i % 2) * 0.01f, null));
    }

    [Fact]
    public void Held_still_a_slow_turn_is_noticed_once_it_passes_the_slack()
    {
        // A turn key at about 3 radians a second, 60 frames a second.
        var watch = new HeadingWatch();
        var turnedOn = -1;
        for (var i = 0; i < 30 && turnedOn < 0; i++)
            if (watch.Turned(1f + i * 0.05f, null)) turnedOn = i;
        Assert.InRange(turnedOn, 3, 4);
    }

    [Fact]
    public void A_turn_the_drive_made_itself_is_no_turn()
    {
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(0f, null));
        watch.Faced();
        Assert.False(watch.Turned(2.5f, null));
        Assert.False(watch.Turned(2.55f, null));
        Assert.False(watch.Turned(2.55f, null));
    }

    [Fact]
    public void A_facing_the_game_applies_a_frame_late_is_no_turn()
    {
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(0f, null));
        watch.Faced();
        Assert.False(watch.Turned(0f, null));
        Assert.False(watch.Turned(2.5f, null));
        Assert.False(watch.Turned(2.5f, null));
        // Settled: a turn from there is the player's.
        Assert.True(watch.Turned(2.8f, null));
    }

    [Fact]
    public void Moving_the_character_coming_round_to_the_steered_heading_is_no_turn()
    {
        var watch = new HeadingWatch();
        for (var r = 0f; r < 1.5f; r += 0.1f) Assert.False(watch.Turned(r, 1.5f));
        Assert.False(watch.Turned(1.5f, 1.5f));
    }

    [Fact]
    public void Moving_a_swing_away_from_the_steered_heading_is_a_turn()
    {
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(1.5f, 1.5f));
        Assert.False(watch.Turned(1.7f, 1.5f));
        Assert.True(watch.Turned(1.85f, 1.5f));
    }

    [Fact]
    public void Moving_a_steered_heading_that_drifts_while_the_rotation_stays_is_no_turn()
    {
        // In the air the character may keep its rotation while the aim at the landing point re-aims every frame.
        var watch = new HeadingWatch();
        for (var i = 0; i < 60; i++) Assert.False(watch.Turned(0f, i * 0.02f));
    }

    [Fact]
    public void A_new_step_half_a_turn_round_is_no_turn_while_the_character_comes_round()
    {
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(0f, 0f));
        Assert.False(watch.Turned(0f, 3f));
        for (var r = 0.2f; r < 3f; r += 0.2f) Assert.False(watch.Turned(r, 3f));
    }

    [Fact]
    public void Moving_a_player_turning_against_the_steering_is_a_turn()
    {
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(1f, 1f));
        var turned = false;
        for (var i = 1; i <= 10 && !turned; i++) turned = watch.Turned(1f - i * 0.05f, 1f);
        Assert.True(turned);
    }

    [Fact]
    public void Turning_across_the_half_turn_wraps_round()
    {
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(3.1f, null));
        Assert.False(watch.Turned(-3.1f, null));
    }

    [Fact]
    public void A_hold_right_after_moving_lets_the_last_turn_finish_first()
    {
        // At a touchdown the drive stops steering while the game still finishes the turn it was making.
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(0f, 1f));
        for (var i = 1; i <= 6; i++) Assert.False(watch.Turned(i * 0.08f, null));
        for (var i = 0; i < 30; i++) Assert.False(watch.Turned(0.48f, null));
        Assert.True(watch.Turned(0.48f + HeadingWatch.StillSlack + 0.02f, null));
    }

    [Fact]
    public void A_turn_key_held_from_a_move_into_a_hold_is_still_noticed()
    {
        // A turn key at about 3 radians a second keeps turning: the hold takes its reference after a bound and sees it.
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(0f, 0f));
        var turnedOn = -1;
        for (var i = 1; i <= 40 && turnedOn < 0; i++)
            if (watch.Turned(i * 0.05f, null)) turnedOn = i;
        Assert.InRange(turnedOn, 1, HeadingWatch.HoldSettleMost + 5);
    }

    [Fact]
    public void A_turn_key_held_into_a_hold_is_noticed_within_the_same_turn_at_a_low_frame_rate()
    {
        // 3 radians a second at 20 frames a second: the wait ends on the turn it lets through, not on a count of frames.
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(0f, 0f));
        var turned = 0f;
        for (var i = 1; i <= 40; i++)
            if (watch.Turned(i * 0.15f, null)) { turned = i * 0.15f; break; }
        Assert.InRange(turned, 0.1f, HeadingWatch.HoldSettleTurn + HeadingWatch.StillSlack + 0.3f);
    }

    [Fact]
    public void One_frame_the_rotation_skips_doesnt_end_the_wait_early()
    {
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(0f, 1f));
        Assert.False(watch.Turned(0.08f, null));
        Assert.False(watch.Turned(0.08f, null));
        for (var i = 2; i <= 5; i++) Assert.False(watch.Turned(i * 0.08f, null));
        for (var i = 0; i < 10; i++) Assert.False(watch.Turned(0.4f, null));
    }
}
