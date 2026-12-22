using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>A Yes the game holds back when its question opens is waited for a moment, then clicked as before.</summary>
public class YesHoldTests
{
    private static readonly DateTime T0 = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void A_yes_that_can_be_clicked_is_never_held()
    {
        var hold = new YesHold();
        Assert.False(hold.Held(At(0), 7, enabled: true));
        Assert.False(hold.Held(At(0.3), 7, enabled: true));
    }

    [Fact]
    public void A_greyed_yes_is_held_for_two_seconds_from_the_first_look_and_no_longer()
    {
        var hold = new YesHold();
        Assert.True(hold.Held(At(0), 7, enabled: false));
        Assert.True(hold.Held(At(0.3), 7, enabled: false));
        Assert.True(hold.Held(At(1.9), 7, enabled: false));
        Assert.False(hold.Held(At(2), 7, enabled: false));
        // A caller that looks before it uses its confirmation up, and the answer itself right after: both are let through.
        Assert.False(hold.Held(At(2), 7, enabled: false));
        Assert.False(hold.Held(At(2.5), 7, enabled: false));
    }

    [Fact]
    public void It_is_let_go_at_once_when_the_game_enables_it()
    {
        var hold = new YesHold();
        Assert.True(hold.Held(At(0), 7, enabled: false));
        Assert.False(hold.Held(At(0.4), 7, enabled: true));
    }

    [Fact]
    public void Another_window_gets_its_own_two_seconds()
    {
        var hold = new YesHold();
        Assert.True(hold.Held(At(0), 7, enabled: false));
        Assert.False(hold.Held(At(2.1), 7, enabled: false));
        Assert.True(hold.Held(At(2.2), 8, enabled: false));
        Assert.True(hold.Held(At(4.1), 8, enabled: false));
        Assert.False(hold.Held(At(4.2), 8, enabled: false));
    }

    [Fact]
    public void The_next_question_under_the_same_id_gets_its_own_two_seconds()
    {
        var hold = new YesHold();
        Assert.True(hold.Held(At(0), 7, enabled: false));
        Assert.False(hold.Held(At(2), 7, enabled: false));
        // No question open: 0.
        Assert.False(hold.Held(At(2.3), 0, enabled: true));
        Assert.True(hold.Held(At(3), 7, enabled: false));
        Assert.True(hold.Held(At(4.9), 7, enabled: false));
        Assert.False(hold.Held(At(5), 7, enabled: false));
    }

    [Fact]
    public void A_question_after_one_answered_on_an_enabled_yes_gets_its_own_two_seconds_under_the_same_id()
    {
        // The game gives a new window the lowest free id, which is the one just closed: nobody looked while none was up.
        var hold = new YesHold();
        Assert.False(hold.Held(At(0), 7, enabled: true));
        Assert.True(hold.Held(At(2.5), 7, enabled: false));
        Assert.True(hold.Held(At(4.4), 7, enabled: false));
        Assert.False(hold.Held(At(4.5), 7, enabled: false));
    }

    [Fact]
    public void A_question_after_a_greyed_yes_was_clicked_gets_its_own_two_seconds_under_the_same_id()
    {
        var hold = new YesHold();
        Assert.True(hold.Held(At(0), 7, enabled: false));
        Assert.False(hold.Held(At(2), 7, enabled: false));
        hold.Clicked();
        Assert.True(hold.Held(At(3), 7, enabled: false));
        Assert.True(hold.Held(At(4.9), 7, enabled: false));
        Assert.False(hold.Held(At(5), 7, enabled: false));
    }

    [Fact]
    public void A_look_after_a_long_gap_starts_afresh()
    {
        // A pause, or a later window that got the same id.
        var hold = new YesHold();
        Assert.True(hold.Held(At(0), 7, enabled: false));
        Assert.True(hold.Held(At(5.1), 7, enabled: false));
        Assert.True(hold.Held(At(7), 7, enabled: false));
        Assert.False(hold.Held(At(7.1), 7, enabled: false));
    }
}
