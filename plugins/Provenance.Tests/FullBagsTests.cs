using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Scrips;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// A tester's report (0.36.0): an order of folklore books bought with Purple Gatherers' Scrips couldn't be started, the
/// Start button saying the inventory had 2 or fewer free slots, although the bags were full of collectables the scrip
/// round would turn in at the appraiser first. Turning those in frees the slots, so the run may start and does that
/// first; bags full of things that pay nothing still block the start, and bags still full after the turn-in stop the run.
/// </summary>
public class FullBagsTests
{
    private const uint Purple = 33913;
    private const int MinFree = 2;

    private static CollectableOption Gathered(uint item, uint job = 16)
        => new(item, job, 90, Purple, 16, 20, 24, 500, 650, 800, job == 16 ? 0 : 1, false);

    private static readonly CollectableOption Sand = Gathered(2);
    private static readonly CollectableOption Log = Gathered(3, job: 17);

    private static Func<uint, IReadOnlyList<int>> Bags(params (uint Item, int Count, int Collectability)[] held)
        => id => held.Where(h => h.Item == id).SelectMany(h => Enumerable.Repeat(h.Collectability, h.Count)).ToList();

    /// <summary>The round as the plan works it out with the bags at the limit: no room to gather, so every cap is none.</summary>
    private static IReadOnlyList<ScripPool> Round(Func<uint, IReadOnlyList<int>> bags, int freeSlots)
    {
        ScripCandidate Candidate(CollectableOption o, double effort)
            => new(ScripPlanner.Recount(new ScripTask(o, 0, 0), 3712, bags)!, effort, false, new HashSet<uint>());
        var pool = ScripPool.Choose(Purple, 3712, new[] { Candidate(Sand, 300), Candidate(Log, 320) }, bags,
            freeSlots - MinFree - ScripPool.BagMargin);
        return pool == null ? Array.Empty<ScripPool>() : new[] { pool };
    }

    [Fact]
    public void Full_bags_with_collectables_the_round_turns_in_let_the_run_start_and_it_turns_them_in_first()
    {
        var bags = Bags((Sand.ItemId, 30, 620), (Log.ItemId, 6, 700));
        var rounds = Round(bags, freeSlots: 2);

        Assert.Equal(FullBagsStart.TurnInFirst, FullBags.AtStart(2, MinFree, rounds, bags));
        // On the way to the appraiser and while turning in, the run's free-slot stop holds back.
        Assert.False(FullBags.SlotStop(2, MinFree, turningInFirst: true));
    }

    [Fact]
    public void Full_bags_with_nothing_that_pays_block_the_start_with_the_reason()
    {
        // Below the appraiser's minimum (500) they pay nothing and stay in the bags.
        var low = Bags((Sand.ItemId, 30, 450));
        Assert.Equal(FullBagsStart.Full, FullBags.AtStart(2, MinFree, Round(low, 2), low));
        // No scrip round at all: nothing is turned in.
        Assert.Equal(FullBagsStart.Full, FullBags.AtStart(1, MinFree, Array.Empty<ScripPool>(), low));
        Assert.Equal("Your inventory has 2 or fewer free slots.", FullBags.Reason(MinFree));
    }

    [Fact]
    public void Bags_above_the_limit_start_as_ever()
    {
        var bags = Bags((Sand.ItemId, 30, 620));
        Assert.Equal(FullBagsStart.Room, FullBags.AtStart(3, MinFree, Round(bags, 3), bags));
    }

    [Fact]
    public void Bags_still_at_the_limit_after_the_turn_in_stop_the_run_with_the_reason()
    {
        Assert.Equal("Turned in the collectables, but your bags still have 2 or fewer free slots. Free up some slots, then start again.",
            FullBags.AfterTurnIn(2, MinFree));
        Assert.Null(FullBags.AfterTurnIn(30, MinFree));
        // From then on the usual free-slot stop applies again.
        Assert.True(FullBags.SlotStop(2, MinFree, turningInFirst: false));
        Assert.False(FullBags.SlotStop(3, MinFree, turningInFirst: false));
    }
}
