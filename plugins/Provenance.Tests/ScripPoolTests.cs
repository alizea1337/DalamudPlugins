using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Scrips;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// A tester's report (0.35.4): the run earned Purple Gatherers' Scrips with only one collectable, a timed node, and stood
/// waiting for its window. The appraiser pays those scrips for several gathered collectables, so a round now earns with
/// any of them, gathering whichever can be gathered now, and ends as soon as the ones in the bags cover what's short.
/// Collectables don't stack either (each takes a slot), so a round never plans more than the bags hold.
/// </summary>
public class ScripPoolTests
{
    private const uint Purple = 33913;
    private const int Plenty = 200;

    private static CollectableOption Gathered(uint item, int low, uint job = 16, int lowAt = 500)
        => new(item, job, 90, Purple, low, low + 4, low + 8, lowAt, lowAt + 150, lowAt + 300, job == 16 ? 0 : 1, false);

    private static readonly CollectableOption Ore = Gathered(1, 16);          // Rarefied White Gold Ore, timed
    private static readonly CollectableOption Sand = Gathered(2, 16);
    private static readonly CollectableOption Log = Gathered(3, 16, job: 17);
    private static readonly CollectableOption Leaf = Gathered(4, 16, job: 17);
    private static readonly CollectableOption Rock = Gathered(5, 16);
    private static readonly CollectableOption Ingot = new(9, 10, 90, Purple, 100, 110, 120, 500, 650, 800, 1, true);

    private static Func<uint, IReadOnlyList<int>> Bags(params (uint Item, int Count, int Collectability)[] held)
        => id => held.Where(h => h.Item == id).SelectMany(h => Enumerable.Repeat(h.Collectability, h.Count)).ToList();

    private static readonly Func<uint, IReadOnlyList<int>> Empty = _ => Array.Empty<int>();

    /// <summary>A candidate as the planner hands it over: the task for the whole shortfall, and the work it takes.</summary>
    private static ScripCandidate Candidate(CollectableOption o, int missing, double effort, bool timed = false,
        Func<uint, IReadOnlyList<int>>? bags = null, params uint[] zones)
        => new(ScripPlanner.Recount(new ScripTask(o, 0, 0), missing, bags)!, effort, timed, zones.ToHashSet());

    private static uint[] Kinds(ScripPool pool) => pool.Kinds.Select(k => k.Option.ItemId).ToArray();

    [Fact]
    public void A_candidate_without_a_time_estimate_is_chosen_after_the_estimated_ones()
    {
        var rough = Candidate(Sand, 3712, 1) with { Estimated = false };   // looks quickest, but has no estimate
        var pool = ScripPool.Choose(Purple, 3712, new[] { rough, Candidate(Ingot, 3712, 500) }, Empty, Plenty)!;
        Assert.Equal(new uint[] { 9 }, Kinds(pool));
    }

    [Fact]
    public void The_work_limit_never_compares_an_estimate_with_a_rough_count()
    {
        // 100 points of time against a rough count of 1 per scrip: not the same unit, so the rough one can't join by the limit.
        var rough = Candidate(Log, 3712, 1, zones: 11) with { Estimated = false };
        var pool = ScripPool.Choose(Purple, 3712, new[] { Candidate(Sand, 3712, 100, zones: 10), rough }, Empty, Plenty)!;
        Assert.Equal(new uint[] { 2 }, Kinds(pool));
        // Only unestimated ones: they are compared by their rough count among themselves, as before.
        var roughOnly = ScripPool.Choose(Purple, 3712, new[]
        {
            Candidate(Sand, 3712, 10, zones: 10) with { Estimated = false },
            Candidate(Log, 3712, 20, zones: 11) with { Estimated = false },
            Candidate(Rock, 3712, 90, zones: 12) with { Estimated = false },
        }, Empty, Plenty)!;
        Assert.Equal(new uint[] { 2, 3 }, Kinds(roughOnly));
    }

    [Fact]
    public void A_timed_item_adds_its_wait_to_an_estimate_and_no_estimate_stays_none()
    {
        Assert.Equal(300 + 2 * ScripPool.TimedNodeWaitSeconds, ScripPool.WithTimedWait(300, 2));
        Assert.Equal(300, ScripPool.WithTimedWait(300, 0));
        Assert.Equal(0, ScripPool.WithTimedWait(0, 3));
    }

    [Fact]
    public void Purple_scrips_can_be_earned_with_several_gathered_collectables_at_once()
    {
        var pool = ScripPool.Choose(Purple, 3712, new[]
        {
            Candidate(Sand, 3712, 300, zones: 10),
            Candidate(Log, 3712, 320, zones: 11),
            Candidate(Rock, 3712, 400, zones: 12),
        }, Empty, Plenty)!;
        Assert.Equal(new uint[] { 2, 3, 5 }, Kinds(pool));
        Assert.Equal(3712, pool.Missing);
    }

    [Fact]
    public void A_normal_node_collectable_joins_so_the_round_never_stands_waiting_for_one_timed_node()
    {
        // The timed ore is the least work by far; the sand, six times as much, still joins as the one normal node.
        var pool = ScripPool.Choose(Purple, 3712, new[]
        {
            Candidate(Ore, 3712, 100, timed: true, zones: 10),
            Candidate(Sand, 3712, 600, zones: 11),
            Candidate(Log, 3712, 900, zones: 12),
        }, Empty, Plenty)!;
        Assert.Equal(new uint[] { 1, 2 }, Kinds(pool));
    }

    [Fact]
    public void Collectables_much_slower_than_the_best_stay_out()
    {
        var pool = ScripPool.Choose(Purple, 3712, new[]
        {
            Candidate(Sand, 3712, 100, zones: 10),
            Candidate(Log, 3712, 290, zones: 11),
            Candidate(Rock, 3712, 310, zones: 12),
        }, Empty, Plenty)!;
        Assert.Equal(new uint[] { 2, 3 }, Kinds(pool));
    }

    [Fact]
    public void No_more_than_four_kinds_are_planned_together()
    {
        var pool = ScripPool.Choose(Purple, 3712, new[]
        {
            Candidate(Sand, 3712, 100, zones: 10),
            Candidate(Log, 3712, 110, zones: 11),
            Candidate(Leaf, 3712, 120, zones: 12),
            Candidate(Rock, 3712, 130, zones: 13),
            Candidate(Ore, 3712, 140, zones: 14),
        }, Empty, Plenty)!;
        Assert.Equal(new uint[] { 2, 3, 4, 5 }, Kinds(pool));
    }

    [Fact]
    public void Crafted_collectables_still_earn_with_one_recipe()
    {
        var pool = ScripPool.Choose(Purple, 400, new[]
        {
            Candidate(Ingot, 400, 30),
            Candidate(Sand, 400, 40, zones: 10),
        }, Empty, Plenty)!;
        Assert.Equal(new uint[] { 9 }, Kinds(pool));
        Assert.Equal(4, pool.Kinds[0].Count);
    }

    [Fact]
    public void Kinds_in_the_same_zone_win_a_tie()
    {
        var pool = ScripPool.Choose(Purple, 3712, new[]
        {
            Candidate(Sand, 3712, 100, zones: 10),
            Candidate(Log, 3712, 150, zones: 11),
            Candidate(Rock, 3712, 150, zones: 10),
            Candidate(Leaf, 3712, 150, zones: 12),
            Candidate(Ore, 3712, 150, zones: 13),
        }, Empty, Plenty)!;
        // Three of the four tie on work; the one where the sand grows comes first, then the planner's own order.
        Assert.Equal(new uint[] { 2, 5, 3, 4 }, Kinds(pool));
    }

    [Fact]
    public void Collectables_of_any_offered_kind_in_the_bags_count_toward_the_round()
    {
        // 50 logs in the bags (16 each) cover 800 of the 3,712: every kind gathers only what covers the rest.
        var bags = Bags((3, 50, 500));
        var pool = ScripPool.Choose(Purple, 3712, new[]
        {
            Candidate(Sand, 3712, 100, bags: bags, zones: 10),
            Candidate(Log, 3712, 1000, bags: bags, zones: 11),
        }, bags, Plenty)!;
        Assert.Equal(new uint[] { 2, 3 }, Kinds(pool));
        var log = pool.Kinds.Single(k => k.Option.ItemId == 3);
        Assert.Equal(50, log.Held);
        Assert.Equal(0, log.Count);                 // far too slow to gather: only turned in
        Assert.Equal(182, pool.Kinds[0].Count);     // (3,712 − 800) / 16
        Assert.Equal(800, ScripPool.Earned(pool, bags));
    }

    [Fact]
    public void Each_kind_still_needs_only_what_covers_the_rest_on_its_own()
    {
        var cheap = Gathered(6, 10);
        var pool = ScripPool.Choose(Purple, 1000, new[]
        {
            Candidate(Sand, 1000, 100, zones: 10),
            Candidate(cheap, 1000, 150, zones: 11),
        }, Empty, Plenty)!;
        Assert.Equal(63, pool.Kinds[0].Count);      // 1,000 / 16, rounded up
        Assert.Equal(100, pool.Kinds[1].Count);     // 1,000 / 10
    }

    [Fact]
    public void A_round_never_plans_more_of_one_kind_than_the_bags_hold()
    {
        var pool = ScripPool.Choose(Purple, 3712, new[]
        {
            Candidate(Sand, 3712, 100, zones: 10),
            Candidate(Log, 3712, 120, zones: 11),
        }, Empty, slotBudget: 9)!;
        Assert.All(pool.Kinds, k => Assert.Equal(9, k.Count));
        Assert.True(pool.CutByBags);
        Assert.False(ScripPool.Choose(Purple, 100, new[] { Candidate(Sand, 100, 10, zones: 10) }, Empty, slotBudget: 9)!.CutByBags);
    }

    [Fact]
    public void Leftovers_below_the_appraisers_minimum_dont_use_up_a_kinds_cap()
    {
        // Three sand below the minimum stay in the bags for good (the appraiser won't take them). The last round needs
        // 32 more scrips: two sand. Those leftovers don't count toward the round, nor do they use up its two.
        var leftovers = Bags((2, 3, 100));
        var pool = ScripPool.Choose(Purple, 32, new[] { Candidate(Sand, 32, 10, bags: leftovers, zones: 10) }, leftovers, Plenty)!;
        Assert.Equal(2, pool.Kinds[0].Count);
        Assert.Equal(2, ScripPool.Left(pool, 2, leftovers, 100, 2));
        Assert.Equal(1, ScripPool.Left(pool, 2, Bags((2, 3, 100), (2, 1, 500)), 100, 2));
        // The same once the round is worked out again on a resume.
        var resumed = ScripHold.Pools(new[] { pool }, recount: true, earnScrips: true, new Dictionary<uint, int> { [Purple] = 32 },
            (_, _) => null, leftovers, Plenty);
        Assert.Equal(2, ScripPool.Left(Assert.Single(resumed), 2, leftovers, 100, 2));
    }

    [Fact]
    public void A_round_with_room_for_only_one_or_two_plans_none_rather_than_a_trip_to_the_appraiser_each()
    {
        var pool = ScripPool.Choose(Purple, 3712, new[] { Candidate(Sand, 3712, 100, zones: 10) }, Empty, slotBudget: ScripPool.MinRoom - 1)!;
        Assert.Equal(0, pool.Kinds[0].Count);
        var enough = ScripPool.Choose(Purple, 3712, new[] { Candidate(Sand, 3712, 100, zones: 10) }, Empty, slotBudget: ScripPool.MinRoom)!;
        Assert.Equal(ScripPool.MinRoom, enough.Kinds[0].Count);
    }

    private static ScripPool SandAndLog(int missing = 400, int slotBudget = Plenty)
        => ScripPool.Choose(Purple, missing, new[]
        {
            Candidate(Sand, missing, 100, zones: 10),
            Candidate(Log, missing, 110, zones: 11),
        }, Empty, slotBudget)!;

    [Fact]
    public void Held_ones_below_the_appraisers_minimum_count_for_nothing()
        => Assert.Equal(16, ScripPool.Earned(SandAndLog(), Bags((2, 1, 500), (2, 5, 499), (3, 3, 120))));

    [Fact]
    public void Higher_collectability_counts_at_its_higher_reward()
        // Sand pays 16 from 500, 20 from 650, 24 from 800.
        => Assert.Equal(16 + 20 + 24, ScripPool.Earned(SandAndLog(), Bags((2, 1, 520), (2, 1, 700), (2, 1, 900))));

    [Fact]
    public void The_round_ends_as_soon_as_the_scrips_in_the_bags_cover_the_shortfall()
    {
        var pool = SandAndLog(missing: 400);
        // 13 sand and 12 logs at the lowest reward: 400 of 400.
        var bags = Bags((2, 13, 500), (3, 12, 500));
        Assert.Equal(ScripRoundState.Covered, ScripPool.State(pool, bags, freeSlots: 100, minFree: 2));
        Assert.Equal(0, ScripPool.Left(pool, 2, bags, 100, 2));
        Assert.Equal(0, ScripPool.Left(pool, 3, bags, 100, 2));
        var short1 = Bags((2, 13, 500), (3, 11, 500));
        Assert.Equal(ScripRoundState.Gathering, ScripPool.State(pool, short1, 100, 2));
        Assert.Equal(1, ScripPool.Left(pool, 2, short1, 100, 2));
        Assert.Equal(1, ScripPool.Left(pool, 3, short1, 100, 2));
    }

    [Fact]
    public void Each_kind_gathers_what_the_rest_still_needs_but_never_past_its_cap()
    {
        var pool = SandAndLog(missing: 400, slotBudget: 10);
        // 10 sand in (160): the sand is at its cap, the logs still gather what covers the other 240, up to theirs.
        var bags = Bags((2, 10, 500));
        Assert.Equal(0, ScripPool.Left(pool, 2, bags, 100, 2));
        Assert.Equal(10, ScripPool.Left(pool, 3, bags, 100, 2));
        Assert.Equal(0, ScripPool.Left(pool, 99, bags, 100, 2));   // not one of the round's kinds
    }

    [Fact]
    public void The_round_ends_early_when_the_bags_are_nearly_full_of_collectables()
    {
        var pool = SandAndLog(missing: 3712);
        var bags = Bags((2, 20, 500));
        // 2 to keep free and 8 for the node being finished: at 10 free slots the round turns in what it has.
        Assert.Equal(ScripRoundState.Gathering, ScripPool.State(pool, bags, freeSlots: 11, minFree: 2));
        Assert.Equal(ScripRoundState.BagsFull, ScripPool.State(pool, bags, freeSlots: 10, minFree: 2));
        Assert.Equal(0, ScripPool.Left(pool, 3, bags, 10, 2));
        // Bags full of other things, none of the round's collectables: nothing to turn in, the run's own slot stop decides.
        Assert.Equal(ScripRoundState.Gathering, ScripPool.State(pool, Empty, freeSlots: 10, minFree: 2));
    }

    [Fact]
    public void A_round_the_bags_limited_still_ends_cut_short_when_a_slot_freed_up_on_the_way()
    {
        // Planned for 10 of each (the bags' room); a cordial used on the way left one slot more, so at the end the bags
        // aren't "nearly full", yet both kinds are at their caps and the round pays less than was short.
        var pool = SandAndLog(missing: 3712, slotBudget: 10);
        var bags = Bags((2, 10, 500), (3, 10, 500));
        Assert.Equal(ScripRoundState.Gathering, ScripPool.State(pool, bags, freeSlots: 11, minFree: 2));
        Assert.True(ScripPool.EndedForRoom(pool, bags, freeSlots: 11, minFree: 2));
        Assert.True(ScripPool.EndedForRoom(pool, bags, freeSlots: 10, minFree: 2));
        // Covered, or a round the bags never limited: not cut short.
        Assert.False(ScripPool.EndedForRoom(SandAndLog(missing: 320, slotBudget: 10), bags, 11, 2));
        Assert.False(ScripPool.EndedForRoom(SandAndLog(missing: 400), Bags((2, 10, 500)), 100, 2));
    }

    [Fact]
    public void A_kind_the_gatherer_cant_reach_ends_the_round_once_the_others_are_in()
    {
        // The sand is at its cap and the logs can't be reached: turn in the sand rather than stop the run.
        var pool = SandAndLog(missing: 400, slotBudget: 10);
        var bags = Bags((2, 10, 500));
        Assert.Equal(10, ScripPool.Left(pool, 3, bags, 100, 2));
        Assert.Equal(0, ScripPool.Left(pool, 3, bags, 100, 2, unreachable: id => id == 3));
        // Nothing in the bags yet: the kind stays, so the gatherer says why it can't get it.
        Assert.Equal(10, ScripPool.Left(pool, 3, Empty, 100, 2, unreachable: id => id == 3));
    }

    [Fact]
    public void Progress_reads_in_scrips_with_a_count_per_kind()
    {
        var pool = SandAndLog(missing: 3722);
        var p = ScripPool.Progress(pool, Bags((2, 12, 500), (2, 2, 100), (3, 31, 700)));
        Assert.Equal(12 * 16 + 31 * 20, p.Earned);
        Assert.Equal(3722, p.Missing);
        Assert.Equal(new[] { (2u, 12), (3u, 31) }, p.PerKind);
    }

    [Fact]
    public void The_run_page_and_the_compact_card_read_the_round_the_same_way()
    {
        var p = new ScripProgress(1240, 3722, new[] { (2u, 12), (5u, 0), (3u, 31) });
        var names = new Dictionary<uint, string> { [2] = "Rarefied Sand", [3] = "Rarefied Log", [5] = "Rarefied Rock" };
        var (main, detail) = p.Text("Purple Gatherers' Scrips", id => names[id]);
        Assert.Equal("1,240 of 3,722 Purple Gatherers' Scrips", main);
        Assert.Equal("12× Rarefied Sand · 31× Rarefied Log", detail);   // kinds with none in yet stay out
        Assert.Equal("", new ScripProgress(0, 3722, new[] { (2u, 0) }).Text("Purple Gatherers' Scrips", id => names[id]).Detail);
    }

    [Fact]
    public void Two_scrips_earned_in_one_round_both_show()
    {
        var names = new Dictionary<uint, string> { [2] = "Rarefied Sand", [7] = "Rarefied Lumber" };
        var (main, detail, fraction) = ScripProgress.Combine(new[]
        {
            (new ScripProgress(1000, 2000, new[] { (2u, 50) }), "Purple Gatherers' Scrips"),
            (new ScripProgress(400, 400, new[] { (7u, 10) }), "Orange Gatherers' Scrips"),
        }, id => names[id]);
        Assert.Equal("1,000 of 2,000 Purple Gatherers' Scrips; 400 of 400 Orange Gatherers' Scrips", main);
        Assert.Equal("50× Rarefied Sand · 10× Rarefied Lumber", detail);
        Assert.Equal(0.75f, fraction);   // half of one, all of the other
    }
}
