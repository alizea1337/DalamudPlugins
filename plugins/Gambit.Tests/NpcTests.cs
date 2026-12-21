using Gambit.Logic;
using Xunit;

namespace Gambit.Tests;

public class NpcTests
{
    private static TriadNpc Npc(uint id, uint zone = 1, float x = 0, float z = 0, uint[]? quests = null, bool any = false) =>
        new(id, 1000 + id, $"npc {id}", $"npc {id}", zone, x, 0, z, quests ?? [], any, [], [], 0);

    [Fact]
    public void AnNpcIsLockedUntilTheTrialAndItsQuestsAreDone()
    {
        var npc = Npc(1, quests: [10, 11]);
        Assert.Equal(NpcState.Locked, NpcStatus.Of(npc, beaten: false, trial: false, done: _ => true));
        Assert.Equal(NpcState.Locked, NpcStatus.Of(npc, false, true, q => q == 10));
        Assert.Equal(NpcState.Open, NpcStatus.Of(npc, false, true, _ => true));
        Assert.Equal(NpcState.Beaten, NpcStatus.Of(npc, true, true, _ => false));
    }

    [Fact]
    public void QuestsJoinedByAnyNeedOnlyOne()
    {
        // The three Grand Company quests: a character can only ever finish one of them.
        var npc = Npc(1, quests: [10, 11, 12], any: true);
        Assert.Equal(NpcState.Open, NpcStatus.Of(npc, false, true, q => q == 12));
        Assert.Equal(NpcState.Locked, NpcStatus.Of(npc, false, true, _ => false));
        Assert.Equal([10u, 11u, 12u], NpcStatus.Missing(npc, _ => false));
        Assert.Equal([11u], NpcStatus.Missing(Npc(2, quests: [10, 11]), q => q == 10));
    }

    [Fact]
    public void TheTourVisitsThisZoneNearestFirstThenTheOtherZonesOneByOne()
    {
        var far = Npc(1, zone: 5, x: 50);
        var near = Npc(2, zone: 5, x: 5);
        var elsewhereA = Npc(3, zone: 9, x: 100);
        var elsewhereB = Npc(4, zone: 9, x: 0);
        var lonely = Npc(5, zone: 7);
        var order = TourOrder.Order([far, elsewhereA, lonely, near, elsewhereB], zone: 5, x: 0, z: 0);
        // Here: nearest, then the next nearest from there. Then the zone with most NPCs from its lowest row, then the rest.
        Assert.Equal([2u, 1u, 3u, 4u, 5u], order.Select(n => n.Id));
    }

    [Fact]
    public void WithinAZoneEachNextStopIsTheNearestToTheLastOne()
    {
        var a = Npc(1, x: 10);
        var b = Npc(2, x: -12);
        var c = Npc(3, x: 21);
        // From 0: a (10) is nearest, then c (11 from a) before b (22 from a).
        Assert.Equal([1u, 3u, 2u], TourOrder.Order([b, c, a], 1, 0, 0).Select(n => n.Id));
    }

    [Fact]
    public void ACardCountsAsGotWhenRegisteredOrHeldAsAnItem()
    {
        // Cards 7, 8, 9 drop as items 70, 80, 90; a won card waits in the inventory until it is used.
        var npc = new TriadNpc(1, 1001, "a", "a", 1, 0, 0, 0, [], false, [7, 8, 9], [70, 80, 90], 10);
        Assert.Equal([9], NpcStatus.CardsLeft(npc, registered: c => c == 7, held: i => i == 80));
        Assert.Empty(NpcStatus.CardsLeft(npc, c => c != 9, i => i == 90));
    }

    [Fact]
    public void AnNpcsDeckKeepsItsFilledSlotsAndItsRulesAsTheSheetGivesThem()
    {
        // TripleTriad sheet: five fixed and five variable card slots, two rule slots; 0 is an empty slot.
        var deck = NpcDeck.From(fixedCards: [12, 0, 40, 0, 0], variable: [7, 8, 0, 0, 0], rules: [1, 1], regional: true);
        Assert.Equal([12, 40], deck.Fixed);
        Assert.Equal([7, 8], deck.Variable);
        // Roulette (row 1) twice rolls two rules, so the rows stay as they are; the flags hold it once.
        Assert.Equal([1u, 1u], deck.RuleRows);
        Assert.Equal(Rules.Roulette, deck.Rules);
        Assert.True(deck.UsesRegionalRules);
        var plain = NpcDeck.From([1, 2, 3, 4, 5], [], [6, 0], false);
        Assert.Equal(Rules.Plus, plain.Rules);
        Assert.Equal([6u], plain.RuleRows);
    }
}
