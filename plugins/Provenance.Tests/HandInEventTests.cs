using System;
using Provenance.Core.Logic.Quests;
using Xunit;

namespace Provenance.Tests;

public class HandInEventTests
{
    private static readonly DateTime T0 = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

    private static HandInEvent Begun()
    {
        var e = new HandInEvent();
        e.Begin();
        return e;
    }

    [Fact]
    public void The_hand_in_talk_and_the_cutscene_after_it_belong_to_the_quest()
    {
        var e = Begun();
        e.Observe(inEvent: true, T0);
        // The talk closes and the cutscene starts a moment later, then a loading screen with no frames in between.
        e.Observe(inEvent: false, T0.AddSeconds(0.2));
        e.Observe(inEvent: true, T0.AddSeconds(0.5));
        e.Observe(inEvent: true, T0.AddSeconds(20));
        Assert.True(e.Ours);
    }

    [Fact]
    public void A_talk_started_after_the_game_went_quiet_is_the_players()
    {
        var e = Begun();
        e.Observe(inEvent: true, T0);
        e.Observe(inEvent: false, T0.AddSeconds(1));
        e.Observe(inEvent: false, T0.AddSeconds(1 + HandInEvent.Gap.TotalSeconds));
        e.Observe(inEvent: true, T0.AddSeconds(4));
        Assert.False(e.Ours);
    }

    [Fact]
    public void Quiet_right_after_the_hand_in_gives_the_same_short_grace()
    {
        var e = Begun();
        e.Observe(inEvent: false, T0);
        Assert.True(e.Ours);
        e.Observe(inEvent: false, T0 + HandInEvent.Gap);
        Assert.False(e.Ours);
    }

    [Fact]
    public void Nothing_is_ours_before_a_hand_in()
    {
        var e = new HandInEvent();
        e.Observe(inEvent: true, T0);
        Assert.False(e.Ours);
    }
}
