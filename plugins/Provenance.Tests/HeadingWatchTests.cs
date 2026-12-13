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
}
