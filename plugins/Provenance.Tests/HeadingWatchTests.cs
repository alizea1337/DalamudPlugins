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
    public void A_hold_after_a_landing_lets_the_game_finish_a_slow_turn_to_the_last_aim()
    {
        // Seen in game: after a touchdown the rotation crept 0.2 radians over many frames towards the last aim of the flight.
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(2.6f, 2.6f));
        Assert.False(watch.Turned(2.6f, 3.6f));
        for (var i = 1; i <= 60; i++) Assert.False(watch.Turned(2.6f + i * 0.0167f, null));
        for (var i = 0; i < 30; i++) Assert.False(watch.Turned(3.6f, null));
        Assert.True(watch.Turned(3.6f + HeadingWatch.StillSlack + 0.02f, null));
    }

    [Fact]
    public void A_turn_key_held_from_a_move_into_a_hold_is_still_noticed()
    {
        // A turn key at about 3 radians a second, away from the last heading: seen within a few frames, at any frame rate.
        foreach (var perFrame in new[] { 0.05f, 0.15f })
        {
            var watch = new HeadingWatch();
            Assert.False(watch.Turned(0f, 0f));
            var turned = 0f;
            for (var i = 1; i <= 40; i++)
                if (watch.Turned(i * perFrame, null)) { turned = i * perFrame; break; }
            Assert.InRange(turned, 0.01f, HeadingWatch.AwaySlack + perFrame + 0.01f);
        }
    }

    [Fact]
    public void A_turn_key_turning_back_from_the_last_aim_is_noticed()
    {
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(0f, 0.5f));
        var turned = false;
        for (var i = 1; i <= 20 && !turned; i++) turned = watch.Turned(-i * 0.05f, null);
        Assert.True(turned);
    }

    [Fact]
    public void One_frame_the_rotation_skips_doesnt_end_the_finishing_turn()
    {
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(0f, 1f));
        Assert.False(watch.Turned(0.08f, null));
        Assert.False(watch.Turned(0.08f, null));
        for (var i = 2; i <= 5; i++) Assert.False(watch.Turned(i * 0.08f, null));
        for (var i = 0; i < 10; i++) Assert.False(watch.Turned(0.4f, null));
    }

    [Fact]
    public void A_slow_finishing_turn_at_a_high_frame_rate_is_not_taken_for_rest()
    {
        // 0.5 radians a second at 144 frames a second, stopping short of the last aim.
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(0f, 1.5f));
        var r = 0f;
        for (var i = 1; i <= 100; i++) Assert.False(watch.Turned(r = i * 0.0035f, null));
        for (var i = 0; i < 30; i++) Assert.False(watch.Turned(r, null));
        Assert.True(watch.Turned(r + HeadingWatch.StillSlack + 0.02f, null));
    }

    [Fact]
    public void In_the_air_an_aim_that_swings_round_over_the_landing_point_is_no_turn()
    {
        // Seen in game: mid-jump the rotation lagged 0.31 behind an aim that swung across the character near the landing point.
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(1.6f, 1.6f, airborne: true));
        for (var i = 1; i <= 10; i++) Assert.False(watch.Turned(1.6f - i * 0.03f, 1.79f, airborne: true));
        Assert.False(watch.Turned(1.30f, 1.0f, airborne: true));
    }

    [Fact]
    public void The_same_swing_on_the_ground_is_a_turn()
    {
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(1.6f, 1.6f));
        var turned = false;
        for (var i = 1; i <= 12 && !turned; i++) turned = watch.Turned(1.6f - i * 0.03f, 1.79f);
        Assert.True(turned);
    }

    [Fact]
    public void In_the_air_a_turn_past_a_quarter_turn_away_is_still_a_turn()
    {
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(0f, 0f, airborne: true));
        var turned = false;
        for (var i = 1; i <= 40 && !turned; i++) turned = watch.Turned(-i * 0.05f, 0f, airborne: true);
        Assert.True(turned);
    }

    [Fact]
    public void After_a_jump_and_its_landing_a_real_turn_still_stops_the_drive()
    {
        var watch = new HeadingWatch();
        Assert.False(watch.Turned(1.6f, 1.6f, airborne: true));
        Assert.False(watch.Turned(1.5f, 1.79f, airborne: true));
        Assert.False(watch.Turned(1.55f, 1.6f, airborne: true));
        // Touchdown: held still, the game finishes its turn to the last aim, then rests.
        Assert.False(watch.Turned(1.58f, null));
        Assert.False(watch.Turned(1.6f, null));
        for (var i = 0; i < 5; i++) Assert.False(watch.Turned(1.6f, null));
        var turned = false;
        for (var i = 1; i <= 10 && !turned; i++) turned = watch.Turned(1.6f + i * 0.05f, null);
        Assert.True(turned);
    }
}
