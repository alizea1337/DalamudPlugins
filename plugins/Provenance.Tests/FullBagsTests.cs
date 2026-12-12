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

    /// <summary>Scrips held and the cap (4,000, as the game has it for scrips).</summary>
    private static readonly Func<uint, int> NoScrips = _ => 0;
    private static readonly Func<uint, int> Cap = _ => 4000;
    private static Func<uint, int> Holding(int scrips) => _ => scrips;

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

        Assert.Equal(FullBagsStart.TurnInFirst, FullBags.AtStart(2, MinFree, rounds, bags, NoScrips, Cap));
        // On the way to the appraiser and while turning in, the run's free-slot stop holds back.
        Assert.False(FullBags.SlotStop(2, MinFree, turningInFirst: true));
    }

    [Fact]
    public void Crafted_collectables_can_free_slots_before_the_rest_of_a_round()
    {
        var crafted = Sand with { Crafted = true };
        var pool = new ScripPool(Purple, 200, new[] { new ScripTask(crafted, 8, 160) });
        var bags = Bags((crafted.ItemId, 3, 620));

        Assert.Equal(FullBagsStart.TurnInFirst, FullBags.AtStart(2, MinFree, new[] { pool }, bags, NoScrips, Cap));
        Assert.False(FullBags.SlotStop(2, MinFree, turningInFirst: true));
        Assert.Null(FullBags.AfterTurnIn(5, MinFree, capped: false));
    }

    [Fact]
    public void Bag_turn_in_waits_for_the_crafter_to_yield_and_close_its_log()
    {
        // A regular pause can leave the log open. Ask for the hand-off even if already paused.
        Assert.Equal(CraftRoomStep.Yield, FullBags.BeforeCraftTurnIn(false, true, false));
        // A craft in flight and its closing log keep getting their ticks, without another yield request.
        Assert.Equal(CraftRoomStep.Wait, FullBags.BeforeCraftTurnIn(false, false, true));
        Assert.Equal(CraftRoomStep.TurnIn, FullBags.BeforeCraftTurnIn(false, true, true));
        Assert.Equal(CraftRoomStep.TurnIn, FullBags.BeforeCraftTurnIn(true, false, false));
    }

    [Fact]
    public void Full_bags_with_nothing_that_pays_block_the_start_with_the_reason()
    {
        // Below the appraiser's minimum (500) they pay nothing and stay in the bags.
        var low = Bags((Sand.ItemId, 30, 450));
        Assert.Equal(FullBagsStart.Full, FullBags.AtStart(2, MinFree, Round(low, 2), low, NoScrips, Cap));
        // No scrip round at all: nothing is turned in.
        Assert.Equal(FullBagsStart.Full, FullBags.AtStart(1, MinFree, Array.Empty<ScripPool>(), low, NoScrips, Cap));
        Assert.Equal("Your inventory has 2 or fewer free slots.", FullBags.Reason(MinFree));
    }

    [Fact]
    public void Full_bags_where_the_turn_in_frees_too_few_slots_block_the_start()
    {
        // Each collectable turned in frees one slot: with none free and the limit at 2, one or two leave the bags at the
        // limit (a teleport and a turn-in for nothing but a stop), three get above it.
        var one = Bags((Sand.ItemId, 1, 620));
        Assert.Equal(FullBagsStart.Full, FullBags.AtStart(0, MinFree, Round(one, 0), one, NoScrips, Cap));
        var two = Bags((Sand.ItemId, 2, 620));
        Assert.Equal(FullBagsStart.Full, FullBags.AtStart(0, MinFree, Round(two, 0), two, NoScrips, Cap));
        var three = Bags((Sand.ItemId, 3, 620));
        Assert.Equal(FullBagsStart.TurnInFirst, FullBags.AtStart(0, MinFree, Round(three, 0), three, NoScrips, Cap));
    }

    [Fact]
    public void Bags_above_the_limit_start_as_ever()
    {
        var bags = Bags((Sand.ItemId, 30, 620));
        Assert.Equal(FullBagsStart.Room, FullBags.AtStart(3, MinFree, Round(bags, 3), bags, NoScrips, Cap));
    }

    [Fact]
    public void Bags_still_at_the_limit_after_the_turn_in_stop_the_run_with_the_reason()
    {
        Assert.Equal("Turned in the collectables, but your bags still have 2 or fewer free slots. Free up some slots, then start again.",
            FullBags.AfterTurnIn(2, MinFree, capped: false));
        Assert.Null(FullBags.AfterTurnIn(30, MinFree, capped: false));
        // From then on the usual free-slot stop applies again.
        Assert.True(FullBags.SlotStop(2, MinFree, turningInFirst: false));
        Assert.False(FullBags.SlotStop(3, MinFree, turningInFirst: false));
    }

    [Fact]
    public void Scrips_near_their_cap_count_only_the_collectables_the_appraiser_still_takes()
    {
        // 30 that pay 16 each would free plenty of slots, but at 3,990 of 4,000 the appraiser takes none of them: the
        // turn-in would end with "took none" after a teleport. The start is blocked, naming the cap.
        var bags = Bags((Sand.ItemId, 30, 620));
        var rounds = Round(bags, 0);
        Assert.Equal(FullBagsStart.AtCap, FullBags.AtStart(0, MinFree, rounds, bags, Holding(3990), Cap));
        Assert.Equal("Your bags have 2 or fewer free slots, and your Purple Gatherers' Scrips are too near their cap to turn in the collectables in them. Spend some, then start again.",
            FullBags.Blocker(0, MinFree, rounds, bags, Holding(3990), Cap, _ => "Purple Gatherers' Scrips"));
        // Room for two under the cap (40): two slots freed leave the bags at the limit.
        Assert.Equal(FullBagsStart.AtCap, FullBags.AtStart(0, MinFree, rounds, bags, Holding(3960), Cap));
        // Room for six (100): enough to get above it.
        Assert.Equal(FullBagsStart.TurnInFirst, FullBags.AtStart(0, MinFree, rounds, bags, Holding(3900), Cap));
        Assert.Null(FullBags.Blocker(0, MinFree, rounds, bags, Holding(3900), Cap, _ => "Purple Gatherers' Scrips"));
        // Too few that pay at all: the bags, not the cap, are in the way.
        var one = Bags((Sand.ItemId, 1, 620));
        Assert.Equal("Your inventory has 2 or fewer free slots.",
            FullBags.Blocker(0, MinFree, Round(one, 0), one, Holding(3990), Cap, _ => "Purple Gatherers' Scrips"));
    }

    [Fact]
    public void A_turn_in_the_scrip_cap_cut_short_stops_naming_the_cap()
    {
        Assert.Equal("A scrip cap or weekly limit blocked a turn-in, and your bags still have 2 or fewer free slots. Free up some slots or spend scrips if at the cap, then start again.",
            FullBags.AfterTurnIn(1, MinFree, capped: true));
        // Capped, but enough went in to get above the limit: on with the run.
        Assert.Null(FullBags.AfterTurnIn(5, MinFree, capped: true));
    }
}
