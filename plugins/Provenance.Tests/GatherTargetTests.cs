using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public class GatherTargetTests
{
    private static Plan PlanFor(uint item, int qty, Dictionary<uint, int>? owned = null)
    {
        var o = new Order();
        o.Add(item, qty);
        return Planner.Build(o, new FakeCatalog(), owned ?? new Dictionary<uint, int>(), new PlannerOptions());
    }

    [Fact]
    public void Targets_are_bag_count_plus_what_is_still_needed()
    {
        // 2 bows: 12 logs, of which 5 are owned (say 3 in the bags, 2 in the saddlebag) -> 7 still to gather.
        var plan = PlanFor(Bow, 2, new Dictionary<uint, int> { [Log] = 5 });
        var targets = GatherTargets.Build(plan, id => id == Log ? 3 : 0);
        var log = targets.Single(t => t.ItemId == Log);
        Assert.Equal(7, log.Remaining);
        Assert.Equal(10u, log.Target);
    }

    [Fact]
    public void Only_gathering_and_fishing_lines_with_something_left_are_included()
    {
        var plan = PlanFor(Bow, 1, new Dictionary<uint, int> { [Ore] = 99 });
        var ids = GatherTargets.Build(plan, _ => 0).Select(t => t.ItemId).ToList();
        Assert.Contains(Log, ids);
        Assert.DoesNotContain(Ore, ids);       // owned
        Assert.DoesNotContain(Lumber, ids);    // crafted
    }

    [Fact]
    public void Timed_items_come_last()
    {
        var o = new Order();
        o.Add(RareLumber, 1);
        o.Add(Lumber, 1);
        var plan = Planner.Build(o, new FakeCatalog(), new Dictionary<uint, int>(), new PlannerOptions());
        var targets = GatherTargets.Build(plan, _ => 0);
        Assert.Equal(Supply.GatherTimed, targets.Last().Supply);
    }

    [Fact]
    public void Done_once_the_bags_hold_every_target()
    {
        var plan = PlanFor(Lumber, 1);
        var targets = GatherTargets.Build(plan, _ => 0);       // 3 logs, 1 wind shard
        Assert.False(GatherTargets.AllDone(targets, id => id == Log ? 3 : 0));
        Assert.Equal(2, GatherTargets.Left(targets.Single(t => t.ItemId == Log), _ => 1));
        Assert.True(GatherTargets.AllDone(targets, id => id == Log ? 5 : 1));
    }

    [Fact]
    public void Gathered_order_items_come_on_top_of_what_is_owned()
    {
        // 1000 owned, 2000 ordered: gather 2000 more, so GatherBuddy Reborn's target is 3000.
        var plan = PlanFor(Log, 2000, new Dictionary<uint, int> { [Log] = 1000 });
        Assert.Equal(2000, plan[Log]!.Remaining);
        var target = GatherTargets.Build(plan, _ => 1000).Single();
        Assert.Equal(3000u, target.Target);
        Assert.Equal(2000, GatherTargets.Left(target, _ => 1000));
        Assert.Equal(0, GatherTargets.Left(target, _ => 3000));
    }

    [Fact]
    public void ProgressCountsItemsNotKinds()
    {
        // The tester's run: one material, 159 to gather, 6 in so far (153 still to get).
        var ore = new GatherTarget(44233, Supply.GatherTimed, 159, 190);
        var p = GatherTargets.Progress(new[] { ore }, _ => 153);
        Assert.Equal(6, p.Got);
        Assert.Equal(159, p.Total);
        Assert.Equal(0, p.KindsDone);
        Assert.Equal(6 / 159f, p.Fraction, 4);
    }

    [Fact]
    public void ProgressAddsUpSeveralMaterialsAndCountsTheCompleteOnes()
    {
        var a = new GatherTarget(1, Supply.Gather, 10, 10);
        var b = new GatherTarget(2, Supply.Fish, 5, 5);
        var left = new Dictionary<uint, int> { [1] = 0, [2] = 3 };
        var p = GatherTargets.Progress(new[] { a, b }, t => left[t.ItemId]);
        Assert.Equal(12, p.Got);
        Assert.Equal(15, p.Total);
        Assert.Equal(1, p.KindsDone);
    }

    [Fact]
    public void ProgressNeverCountsMoreThanTheTargetOrBelowNothing()
    {
        var a = new GatherTarget(1, Supply.Gather, 4, 4);
        Assert.Equal(0, GatherTargets.Progress(new[] { a }, _ => 9).Got);
        Assert.Equal(1f, GatherTargets.Progress(new GatherTarget[0], _ => 0).Fraction);
    }

    /// <summary>What a failure of the fisher belongs to: the gatherer can still get the rest.</summary>
    [Fact]
    public void Only_fish_and_what_is_reduced_from_fish_alone_needs_the_fisher()
    {
        GatherTarget Of(uint item, Supply supply) => new(item, supply, 1, 1);
        GatherTarget fish = Of(1, Supply.Fish), ore = Of(2, Supply.Gather), fromFish = Of(3, Supply.Reduce), fromBoth = Of(4, Supply.Reduce);
        GatherTarget[] work = [fish, ore, Of(31, Supply.Fish), Of(41, Supply.Fish), Of(42, Supply.GatherTimed)];
        var reduceFor = new Dictionary<uint, GatherTarget> { [31] = fromFish, [41] = fromBoth, [42] = fromBoth };

        Assert.Equal(new uint[] { 1, 3 }, new[] { fish, ore, fromFish, fromBoth }.Where(t => GatherTargets.NeedsFisher(t, work, reduceFor)).Select(t => t.ItemId));
    }

    /// <summary>The node of one collectable couldn't be reached: what it is reduced to is only lost when no other collectable can bring it.</summary>
    [Fact]
    public void A_reduction_with_another_collectable_to_get_is_not_lost()
    {
        GatherTarget Of(uint item, Supply supply) => new(item, supply, 1, 1);
        GatherTarget sand = Of(3, Supply.Reduce), clay = Of(4, Supply.Reduce);
        GatherTarget[] work = [Of(2, Supply.Gather), Of(31, Supply.Gather), Of(32, Supply.Fish), Of(41, Supply.Gather)];
        var reduceFor = new Dictionary<uint, GatherTarget> { [31] = sand, [32] = sand, [41] = clay };

        Assert.Equal(new uint[] { 2, 4 }, GatherTargets.Lost([2, 31, 41], work, reduceFor, _ => true));
        // The fish can't be caught either.
        Assert.Equal(new uint[] { 2, 3, 4 }, GatherTargets.Lost([2, 31, 41], work, reduceFor, w => w.ItemId != 32));
        Assert.Empty(GatherTargets.Lost([31], work, reduceFor, _ => true));
    }

    /// <summary>The recipes know what a collectable is reduced to, not the collectable: its node's failure belongs to the former.</summary>
    [Fact]
    public void A_collectable_that_could_not_be_gathered_stands_for_what_it_is_reduced_to()
    {
        var sand = new GatherTarget(3, Supply.Reduce, 1, 1);
        var reduceFor = new Dictionary<uint, GatherTarget> { [31] = sand, [32] = sand };

        Assert.Equal(new uint[] { 3, 5 }, GatherTargets.Results([31, 5, 32], reduceFor));
    }
}
