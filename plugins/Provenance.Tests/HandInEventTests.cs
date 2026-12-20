using Provenance.Core.Logic.Quests;
using Xunit;

namespace Provenance.Tests;

public class HandInEventTests
{
    private const ulong Ender = 0x4000_0001, Stranger = 0x4000_0002;

    [Fact]
    public void The_hand_in_talk_cutscene_and_zone_change_belong_to_the_quest()
    {
        var e = new HandInEvent();
        e.Begin(Ender);
        e.Observe(Ender);
        // A cutscene or a loading screen clears the target.
        e.Observe(0);
        e.Observe(Ender);
        Assert.True(e.Ours);
    }

    [Fact]
    public void Talking_to_someone_else_makes_every_talk_after_it_the_players()
    {
        var e = new HandInEvent();
        e.Begin(Ender);
        e.Observe(Stranger);
        e.Observe(Ender);
        Assert.False(e.Ours);
        e.Begin(Stranger);
        Assert.True(e.Ours);
    }

    [Fact]
    public void A_hand_in_with_nothing_targeted_is_left_by_the_first_target()
    {
        var e = new HandInEvent();
        e.Begin(0);
        e.Observe(0);
        Assert.True(e.Ours);
        e.Observe(Stranger);
        Assert.False(e.Ours);
    }

    [Fact]
    public void Nothing_is_ours_before_a_hand_in()
    {
        var e = new HandInEvent();
        e.Observe(0);
        Assert.False(e.Ours);
    }
}
