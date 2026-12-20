using Provenance.Core.Logic.Quests;
using Xunit;

namespace Provenance.Tests;

public class HandInEventTests
{
    private const uint Ender = 1001, Stranger = 1002, Cutscene = 2001;

    [Fact]
    public void The_hand_in_talk_cutscene_and_zone_change_belong_to_the_quest()
    {
        var e = new HandInEvent();
        e.Begin(Ender, Ender);
        // A cutscene or a loading screen clears the target; the ender in the new zone is another object with the same id.
        e.Observe(0);
        e.Observe(Ender);
        Assert.True(e.Ours);
    }

    [Fact]
    public void A_hand_in_with_nothing_targeted_still_owns_the_enders_talk()
    {
        var e = new HandInEvent();
        e.Begin(Ender, 0);
        e.Observe(Ender);
        Assert.True(e.Ours);
    }

    [Fact]
    public void Whoever_was_targeted_at_the_hand_in_counts_as_the_quests()
    {
        var e = new HandInEvent();
        e.Begin(Ender, Cutscene);
        e.Observe(Cutscene);
        Assert.True(e.Ours);
    }

    [Fact]
    public void Talking_to_someone_else_makes_every_talk_after_it_the_players()
    {
        var e = new HandInEvent();
        e.Begin(Ender, Ender);
        e.Observe(Stranger);
        e.Observe(Ender);
        Assert.False(e.Ours);
        e.Begin(Stranger, 0);
        Assert.True(e.Ours);
    }

    [Fact]
    public void Nothing_is_ours_before_a_hand_in()
    {
        var e = new HandInEvent();
        e.Observe(0);
        Assert.False(e.Ours);
    }
}
