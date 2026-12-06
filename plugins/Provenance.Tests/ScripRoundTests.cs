using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Scrips;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// A round that earns with several gathered collectables, across rebuilds, a resume after a settings change, and a
/// round the bags cut short (collectables don't stack: a tester's run stopped at "Only 2 inventory slots left").
/// </summary>
public class ScripRoundTests
{
    private const uint Purple = 33913;

    private static CollectableOption Gathered(uint item, int low)
        => new(item, 16, 90, Purple, low, low + 4, low + 8, 500, 650, 800, 0, false);

    private static readonly CollectableOption Ore = Gathered(1, 16);
    private static readonly CollectableOption Sand = Gathered(2, 16);
    private static readonly CollectableOption Rock = Gathered(3, 16);

    private static ScripPool Round(int missing, params (CollectableOption Option, int Count)[] kinds)
        => new(Purple, missing, kinds.Select(k => new ScripTask(k.Option, k.Count, k.Count * k.Option.LowReward)).ToList());

    private static Func<uint, IReadOnlyList<int>> Bags(params (uint Item, int Count)[] held)
        => id => held.Where(h => h.Item == id).SelectMany(h => Enumerable.Repeat(500, h.Count)).ToList();

    private static readonly Dictionary<uint, int> Short1000 = new() { [Purple] = 1000 };

    [Fact]
    public void A_running_round_keeps_its_kinds_and_shortfall_on_a_rebuild()
    {
        // The bags and the scrips change as the round gathers; an ordinary rebuild never picks again or counts again.
        var held = new[] { Round(3712, (Ore, 232), (Sand, 232)) };
        var pools = ScripHold.Pools(held, recount: false, earnScrips: true, Short1000, (_, _) => Round(1000, (Rock, 63)));
        var round = Assert.Single(pools);
        Assert.Equal(3712, round.Missing);
        Assert.Equal(new uint[] { 1, 2 }, round.Kinds.Select(k => k.Option.ItemId));
    }

    [Fact]
    public void Resumed_after_a_settings_change_the_kinds_already_in_the_bags_stay_in_the_round()
    {
        // Resumed: the shortfall comes from the budget again and the kinds are chosen again; the ore gathered so far is
        // no longer chosen but still goes to the appraiser with this round. The sand, with none gathered, just drops out.
        var held = new[] { Round(3712, (Ore, 232), (Sand, 232)) };
        var bags = Bags((1, 12));
        var pools = ScripHold.Pools(held, recount: true, earnScrips: true, Short1000, (_, _) => Round(1000, (Rock, 63)), bags);
        var round = Assert.Single(pools);
        Assert.Equal(1000, round.Missing);
        Assert.Equal(new uint[] { 3, 1 }, round.Kinds.Select(k => k.Option.ItemId));
        var ore = round.Kinds[1];
        Assert.Equal(0, ore.Count);    // turned in, not gathered any more
        Assert.Equal(12, ore.Held);
        Assert.Empty(ScripHold.TurnInFirst(held, pools, id => bags(id).Count));
    }

    [Fact]
    public void A_kind_no_longer_offered_with_some_in_the_bags_is_turned_in_once()
    {
        // Resumed with nothing short any more: the round ends, and the ore already gathered goes to the appraiser once.
        var held = new[] { Round(3712, (Ore, 232), (Sand, 232)) };
        var bags = Bags((1, 12));
        var pools = ScripHold.Pools(held, recount: true, earnScrips: true, new Dictionary<uint, int>(), (_, _) => null, bags);
        Assert.Empty(pools);
        Assert.Equal(new uint[] { 1 }, ScripHold.TurnInFirst(held, pools, id => bags(id).Count));
    }

    [Fact]
    public void A_round_cut_short_by_full_bags_counts_as_progress()
    {
        // Two rounds without buying anything; the third ended because the bags were full of collectables. A big batch
        // with little bag room takes many such rounds, each one earning scrips, so the run goes on.
        Assert.Equal((ScripRoundStep.AnotherRound, 0),
            ScripRoundEnd.After(turnedInAny: true, leftover: false, stillShort: true, rounds: 2, buysNow: false, cutShort: true));
        Assert.Equal((ScripRoundStep.BookStop, 0),
            ScripRoundEnd.After(turnedInAny: true, leftover: false, stillShort: true, rounds: 2, buysNow: true, cutShort: true));
        // Cut short but the appraiser took none: another round would end the same way.
        Assert.Equal((ScripRoundStep.StopNoneTaken, 2),
            ScripRoundEnd.After(turnedInAny: false, leftover: false, stillShort: true, rounds: 2, buysNow: false, cutShort: true));
    }
}
