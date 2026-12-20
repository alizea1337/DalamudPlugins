using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Scrips;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

/// <summary>
/// A tester's report (0.35.3): a run set out to gather 232 Rarefied White Gold Ore for about 3,712 Purple Gatherers'
/// Scrips while about 45 of them were already in the bags, and "Count ordered items I already have" changed nothing.
/// Collectables of the round's kind in the bags pay scrips when turned in, so they count toward the scrips to earn
/// (at their own collectability, none below the appraiser's minimum), whatever that option says.
/// </summary>
public class ScripHeldCollectablesTests
{
    private const uint Purple = 33913;
    private const uint Ore = 44000;

    // Gathered, 16 scrips each at the lowest reward: 3,712 scrips short is 232 of them.
    private static readonly CollectableOption RarefiedOre = new(Ore, 16, 90, Purple, LowReward: 16, MidReward: 20, HighReward: 24,
        LowCollectability: 500, MidCollectability: 650, HighCollectability: 800, Tab: 0, Crafted: false);

    private static Func<uint, IReadOnlyList<int>> Bags(uint item, params int[] collectability)
        => id => id == item ? collectability : Array.Empty<int>();

    private static int[] Many(int count, int collectability) => Enumerable.Repeat(collectability, count).ToArray();

    [Fact]
    public void Collectables_already_in_the_bags_are_taken_off_what_the_round_gathers()
    {
        var task = ScripPlanner.Plan(Purple, 3712, new[] { RarefiedOre }, _ => 100, inBags: Bags(Ore, Many(45, 500)))!;
        Assert.Equal(187, task.Count);     // 232 less the 45 held, each worth the lowest reward
        Assert.Equal(45, task.Held);
        Assert.Equal(3712, task.Expected); // the round still pays what was short
    }

    [Fact]
    public void Held_ones_below_the_appraisers_minimum_do_not_count()
    {
        var task = ScripPlanner.Plan(Purple, 3712, new[] { RarefiedOre }, _ => 100, inBags: Bags(Ore, Many(45, 499)))!;
        Assert.Equal(232, task.Count);
        Assert.Equal(0, task.Held);
    }

    [Fact]
    public void Held_ones_count_at_the_reward_their_collectability_reaches()
    {
        // 10 at 800+ pay 24 each, 10 at 650+ pay 20: 440 of 3,712, the rest 3,272 at 16 each is 205 (204.5 rounded up).
        var held = Many(10, 800).Concat(Many(10, 700)).ToArray();
        var task = ScripPlanner.Plan(Purple, 3712, new[] { RarefiedOre }, _ => 100, inBags: Bags(Ore, held))!;
        Assert.Equal(205, task.Count);
        Assert.Equal(20, task.Held);
        Assert.Equal(440 + 205 * 16, task.Expected);
    }

    [Fact]
    public void Enough_held_means_a_round_that_only_turns_them_in()
    {
        var task = ScripPlanner.Plan(Purple, 300, new[] { RarefiedOre }, _ => 100, inBags: Bags(Ore, Many(45, 500)))!;
        Assert.Equal(0, task.Count);
        Assert.Equal(45, task.Held);
        Assert.Equal(720, task.Expected);
    }

    [Theory]
    [InlineData(0, 20, 12, 0)]  // The held items cover a turn-in-only round.
    [InlineData(2, 20, 3, 3)]   // Three slots remain above the run's stop threshold.
    [InlineData(2, 2, 10, 2)]   // Only two more recipes have all their materials.
    [InlineData(2, 70, 30, 20)] // Keep the existing per-round limit.
    public void Spare_materials_only_extend_a_planned_craft(int planned, int materials, int slots, int expected)
    {
        var task = new ScripTask(RarefiedOre with { Crafted = true }, planned, 120);
        Assert.Equal(expected, task.ExtraCrafts(materials, slots));
    }

    [Fact]
    public void Extra_crafts_use_only_what_the_round_added_to_the_bags_never_the_players_own_stock()
    {
        // 90 of the main material were the player's before the round; the round left 6 more of it. Crystals count as
        // the bags hold them here (the run may use the player's stock).
        const uint material = 5001, second = 5002, crystal = 2;
        var ingredients = new[] { (material, 2), (second, 1), (crystal, 3) };
        var atStart = new Dictionary<uint, int> { [material] = 90, [second] = 4, [crystal] = 500 };
        var now = new Dictionary<uint, int> { [material] = 96, [second] = 9, [crystal] = 470 };
        int? Start(uint id) => atStart.TryGetValue(id, out var n) ? n : null;
        Assert.Equal(3, ScripTask.MaterialsForExtras(ingredients, id => now[id], Start, id => id == crystal));
        // Nothing gathered beyond the plan: no extras, though the bags hold plenty.
        Assert.Equal(0, ScripTask.MaterialsForExtras(ingredients, id => atStart[id], Start, id => id == crystal));
        // Fewer than at the start (the round's crafts used own stock): none, never a negative count.
        Assert.Equal(0, ScripTask.MaterialsForExtras(ingredients, id => atStart[id] - 5, Start, id => id == crystal));
        // An ingredient never counted at the start (the round changed since): unknown, so no extras rather than all of it.
        atStart.Remove(second);
        Assert.Equal(0, ScripTask.MaterialsForExtras(ingredients, id => now[id], Start, id => id == crystal));
    }

    [Fact]
    public void The_collectable_already_in_the_bags_is_the_easier_pick()
    {
        // Without held ones the cheaper-per-scrip option wins; 45 ore in the bags leave far fewer to gather.
        var better = RarefiedOre with { ItemId = 44001, LowReward = 18 }; // 207 to gather against 232, or 187 with 45 held
        var options = new[] { RarefiedOre, better };
        Assert.Equal(44001u, ScripPlanner.Plan(Purple, 3712, options, _ => 100)!.Option.ItemId);
        var task = ScripPlanner.Plan(Purple, 3712, options, _ => 100, inBags: Bags(Ore, Many(45, 500)))!;
        Assert.Equal(Ore, task.Option.ItemId);
        Assert.Equal(187, task.Count);
    }

    [Fact]
    public void Counted_again_on_resuming_the_ones_in_the_bags_count_too()
    {
        // Paused after gathering 30 on top of the 45: still 3,712 short (nothing turned in yet), 157 left to gather.
        var held = new[] { new ScripPool(Purple, 3712, new[] { new ScripTask(RarefiedOre, 187, 3712, 45) }) };
        var pools = ScripHold.Pools(held, recount: true, earnScrips: true, new Dictionary<uint, int> { [Purple] = 3712 },
            (_, _) => null, Bags(Ore, Many(75, 500)));
        Assert.Equal(new[] { new ScripTask(RarefiedOre, 157, 3712, 75) }, Assert.Single(pools).Kinds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_round_gathers_its_count_whatever_count_ordered_items_says(bool countOwned)
    {
        // The held ones are already taken off the count: the plan must not take them off again (option on), nor what
        // was gathered since the run began (a run planning again mid-way).
        var log = RarefiedOre with { ItemId = TimedLog };
        var task = new ScripTask(log, 187, 3712, 45);
        var owned = new Dictionary<uint, int> { [TimedLog] = 45 };
        var options = new PlannerOptions { CountOwnedTargets = countOwned, TargetGained = (_, _) => 45 };
        var plan = ScripPlanner.PlanRound(new[] { task }, new FakeCatalog(), owned, options);
        Assert.Equal(187, plan[TimedLog]!.Remaining);
    }

    [Fact]
    public void A_fishing_round_plans_bait_for_the_shortfall_and_returns_to_the_appraiser_with_paying_fish()
    {
        var fish = RarefiedOre with { ItemId = Trout, ClassJobId = 18 };
        var bags = Bags(Trout, 499, 500);
        var task = ScripPlanner.Plan(Purple, 48, [fish], _ => 100, inBags: bags)!;
        var pool = ScripPool.Choose(Purple, 48, [new ScripCandidate(task, 1, false, new HashSet<uint>())], bags, 20)!;
        var options = new PlannerOptions { FishBaits = _ => [(Lugworm, 1.5)], VendorMaxPrice = 2000 };
        var plan = ScripPlanner.PlanRound(pool.Kinds, new FakeCatalog(), new Dictionary<uint, int> { [Trout] = 2 }, options);

        Assert.Equal(Supply.Fish, plan[Trout]!.Supply);
        Assert.Equal(2, plan[Trout]!.Remaining);
        Assert.Equal(3, plan[Lugworm]!.Needed);
        Assert.Equal(ScripRoundState.BagsFull, ScripPool.State(pool, bags, freeSlots: 6, minFree: 2));
        Assert.Equal(FullBagsStart.TurnInFirst, FullBags.AtStart(2, 2, [pool], bags, _ => 0, _ => 4000));
        Assert.Equal(FullBagsStart.AtCap, FullBags.AtStart(2, 2, [pool], bags, _ => 3999, _ => 4000));
        Assert.Equal(ScripRoundState.Covered, ScripPool.State(pool, Bags(Trout, 499, 500, 500, 500), 20, 2));
    }

    [Fact]
    public void A_round_with_nothing_left_to_gather_plans_nothing()
    {
        var task = new ScripTask(RarefiedOre with { ItemId = TimedLog }, 0, 720, 45);
        var plan = ScripPlanner.PlanRound(new[] { task }, new FakeCatalog(), new Dictionary<uint, int>(), new PlannerOptions());
        Assert.Empty(plan.Lines);
        Assert.Empty(plan.Missing);
    }
}
