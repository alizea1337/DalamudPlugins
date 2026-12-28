using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

/// <summary>The log says from when the game would have taken a craft's first action, to judge the fixed second before it.</summary>
public sealed class FirstCraftActionTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void Says_since_when_the_action_was_possible_and_when_it_was_sent()
    {
        var first = new FirstCraftAction();
        first.Look(S(0), animationLock: 0.6f, usable: false);
        first.Look(S(0.4), animationLock: 0, usable: false);
        first.Look(S(0.5), animationLock: 0, usable: true);
        first.Look(S(1), animationLock: 0, usable: true);
        Assert.Equal("possible from 0.5 s after the window opened (no animation lock from 0.4 s), sent at 1.0 s", first.Sent(S(1)));
    }

    [Fact]
    public void A_moment_in_between_that_didnt_last_doesnt_count()
    {
        var first = new FirstCraftAction();
        first.Look(S(0), animationLock: 0, usable: true);
        first.Look(S(0.2), animationLock: 0.5f, usable: true);
        first.Look(S(0.7), animationLock: 0, usable: true);
        Assert.Equal("possible from 0.7 s after the window opened (no animation lock from 0.7 s), sent at 1.0 s", first.Sent(S(1)));
    }

    [Fact]
    public void An_action_the_game_never_offered_is_said_as_such()
    {
        var first = new FirstCraftAction();
        first.Look(S(0.3), animationLock: 0, usable: false);
        Assert.Equal("not possible before (no animation lock from 0.3 s), sent at 1.0 s", first.Sent(S(1)));
        Assert.Equal("not possible before, sent at 1.0 s", new FirstCraftAction().Sent(S(1)));
    }
}
