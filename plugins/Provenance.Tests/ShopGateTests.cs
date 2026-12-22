using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;
using Xunit;

namespace Provenance.Tests;

public class ShopGateTests
{
    private const uint ReachLong = 68477, Boutique = 69139, TacoTime = 70996, Mastery = 1558;

    private static ShopLock? Lock(ShopGate gate, uint[] done, bool? achieved = null, bool known = true)
        => gate.Lock(known, id => Array.IndexOf(done, id) >= 0, _ => achieved);

    [Fact]
    public void A_shop_that_asks_for_nothing_is_open()
        => Assert.Null(Lock(ShopGate.None, []));

    [Fact]
    public void Every_quest_on_the_way_has_to_be_done_and_the_first_one_missing_is_named()
    {
        var gate = ShopGate.None.And(ReachLong).And(Boutique);
        Assert.Equal(new ShopLock(Quest: ReachLong), Lock(gate, []));
        Assert.Equal(new ShopLock(Quest: Boutique), Lock(gate, [ReachLong]));
        Assert.Null(Lock(gate, [ReachLong, Boutique]));
    }

    [Fact]
    public void Going_on_along_one_way_leaves_the_other_ways_as_they_were()
    {
        var greeting = ShopGate.None.And(ReachLong);
        _ = greeting.And(Boutique);
        Assert.Null(Lock(greeting, [ReachLong]));
    }

    [Fact]
    public void Nothing_asked_for_adds_nothing()
        => Assert.Same(ShopGate.None, ShopGate.None.And(0).And(0, 0));

    [Fact]
    public void An_achievement_closes_it_until_it_is_earned()
    {
        var gate = ShopGate.None.And(ReachLong, Mastery);
        Assert.Equal(new ShopLock(Quest: ReachLong), Lock(gate, [], achieved: false));
        Assert.Equal(new ShopLock(Achievement: Mastery), Lock(gate, [ReachLong], achieved: false));
        Assert.Null(Lock(gate, [ReachLong], achieved: true));
    }

    [Fact]
    public void Of_two_quests_named_together_either_one_opens_it_and_both_are_named()
    {
        var gate = ShopGate.None.And(ReachLong).AndAny([Boutique, TacoTime]);
        Assert.Equal(new ShopLock(Quest: Boutique, OrQuest: TacoTime), Lock(gate, [ReachLong]));
        Assert.Null(Lock(gate, [ReachLong, Boutique]));
        Assert.Null(Lock(gate, [ReachLong, TacoTime]));
        Assert.Equal(new ShopLock(Quest: ReachLong), Lock(gate, [TacoTime]));
        Assert.Null(Lock(gate, [], known: false));
        // What comes after on the way keeps them.
        Assert.Equal(new ShopLock(Quest: Boutique, OrQuest: TacoTime), Lock(gate.And(0, Mastery), [ReachLong], achieved: true));
    }

    [Fact]
    public void An_npc_that_only_stands_there_after_a_quest_starts_closed()
    {
        const uint BolJavaw = 1058168, Soemrwyb = 1000999;
        var gate = ShopGate.None.And(NpcGates.StandsAfter(BolJavaw));
        Assert.Equal(new ShopLock(Quest: TacoTime), Lock(gate, []));
        Assert.Null(Lock(gate, [TacoTime]));
        Assert.Same(ShopGate.None, ShopGate.None.And(NpcGates.StandsAfter(Soemrwyb)));
    }

    [Fact]
    public void What_cannot_be_read_closes_nothing()
    {
        // No character loaded: nobody to ask about.
        Assert.Null(Lock(ShopGate.None.And(ReachLong, Mastery), [], achieved: false, known: false));
        // The achievements can't be read (a game update moved the function).
        Assert.Null(Lock(ShopGate.None.And(0, Mastery), [], achieved: null));
    }
}
