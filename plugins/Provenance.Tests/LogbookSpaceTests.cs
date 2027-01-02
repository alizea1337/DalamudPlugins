using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public partial class LogbookBatchSessionTests
{
    [Theory]
    [InlineData(true, 8, 5)]
    [InlineData(false, 8, 5)]
    [InlineData(true, 13, 10)]
    public void Tight_bags_pick_one_confirmed_room_maker_then_recheck_the_bags(bool sell, int free, int reserve)
    {
        var seller = new SaleVisit();
        var worker = new Worker { Room = new(free, reserve, 10) };
        worker.Facts[File.Id] = Needs([]) with { SpaceGain = 1 };
        worker.Facts[Pick.Id] = Needs([]) with { SpaceGain = 2 };
        var run = new LogSession(worker, [File, Saw, Pick], 5000, sales: seller);
        Frames(run, Now, sell: sell, free: free);
        Assert.Equal(0, seller.Visits);
        Assert.Equal(Ids(Pick), Assert.Single(worker.Batches).Ids);
        Assert.Equal(2, worker.ProbeCalls[Pick.Id]);
        Assert.Equal(0, run.Added);
        worker.Credit[Pick.Id] = worker.Finished = true;
        worker.Room = new(25, reserve, 10);
        Frames(run, Now.AddMinutes(1), sell: sell, free: 25);
        Assert.Equal(0, seller.Visits);
        Assert.Equal(1, run.Added);
        Assert.Equal(Ids(File, Saw), worker.Batches.Last().Ids);
        Assert.Null(worker.Space);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Lost_space_after_departure_yields_once_without_credit_or_a_premature_sale(bool review, bool pause)
    {
        var seller = new SaleVisit();
        var worker = new Worker { Room = new(4, 2, null) };
        worker.Facts[Pick.Id] = Needs([]) with { SpaceGain = 1 };
        var run = new LogSession(worker, [Pick, Saw], 5000, sales: seller);
        Frames(run, Now, sell: true, free: 4);
        Assert.Equal(Ids(Pick), Assert.Single(worker.Batches).Ids);
        var space = Assert.IsType<SpaceCraft>(worker.Space);
        Assert.False(space.Check(null, null, new(3, 2, _ => 999, _ => true)));
        Frames(run, Now.AddSeconds(1), sell: true, free: 3);
        Assert.Equal(1, worker.Handoffs);
        Assert.Equal(0, seller.Visits);
        Assert.False(worker.Cancelled);
        if (pause) run.Pause(Now.AddSeconds(2));
        worker.Finished = true;
        if (review) { worker.NeedsReview = true; worker.Failure = "Review the last action."; }
        Frames(run, Now.AddSeconds(3), sell: true, free: 3);
        Assert.True(worker.Cancelled);
        Assert.Single(worker.Batches);
        Assert.Equal(0, run.Added);
        Assert.Equal(review || pause, run.Paused);
        Assert.Equal(review || pause ? 0 : 1, seller.Visits);
        if (!review && !pause) Assert.Equal(Ids(Saw, Pick), Assert.Single(seller.Asked).KeepFor);
    }

    [Theory]
    [InlineData("retainer")]
    [InlineData("gil")]
    [InlineData("scrip")]
    [InlineData("gather")]
    [InlineData("timed")]
    [InlineData("blocked")]
    [InlineData("no gain")]
    [InlineData("stale")]
    [InlineData("reserve")]
    [InlineData("too many stacks")]
    public void Space_detour_cannot_authorise_an_errand_or_bypass_a_stop(string kind)
    {
        var seller = new SaleVisit();
        var free = kind == "reserve" ? 5 : 8;
        var worker = new Worker { Room = new(free, 5, null) };
        var ready = Needs([]) with { SpaceGain = 2 };
        worker.Facts[Pick.Id] = kind switch
        {
            "retainer" => ready with { FromRetainers = true },
            "gil" => ready with { Gil = 20 },
            "scrip" => ready with { Scrips = true },
            "gather" => Needs([Ore]) with { SpaceGain = 2 },
            "timed" => Needs([], [TimedLog]) with { SpaceGain = 2 },
            "blocked" => LogBatchFacts.BlockedBy("locked") with { SpaceGain = 2 },
            "no gain" => Needs([]),
            "too many stacks" => ready with { Stacks = BagStacks.AllAtOnce(new HashSet<uint> { 70, 71, 72 }) },
            _ => ready,
        };
        if (kind == "stale") worker.OnRecheck = Needs([Ore]);
        var run = new LogSession(worker, [Pick, Saw], 5000, sales: seller);
        Frames(run, Now, securityStop: kind == "reserve" ? "Bag reserve" : null, sell: true, free: free);
        Assert.Empty(worker.Batches);
        Assert.Equal(1, seller.Visits);
        Assert.Equal(Ids(Saw, Pick), Assert.Single(seller.Asked).KeepFor);
    }

    [Fact]
    public void A_shortage_on_the_way_returns_the_entry_for_normal_planning()
    {
        var worker = new Worker { Room = new(4, 2, null) };
        worker.Facts[Pick.Id] = Needs([]) with { SpaceGain = 1 };
        var run = Make(worker, Pick);
        Frames(run, Now, free: 4);
        var space = Assert.IsType<SpaceCraft>(worker.Space);
        Assert.True(SpaceCraft.ReturnOnShortage(false, recipe => space.Check(recipe, null, new(4, 2, _ => 999, _ => true))));
        Assert.True(space.Withdrawn);
        worker.Facts[Pick.Id] = Needs([Ore]);
        Frames(run, Now.AddSeconds(1), free: 4);
        Assert.Equal(1, worker.Handoffs);
        worker.Finished = true;
        Frames(run, Now.AddSeconds(2), free: 4);
        Assert.Equal(2, worker.Batches.Count);
        Assert.Equal(Ids(Pick), worker.Batches.Last().Ids);
        Assert.Null(worker.Space);
        Assert.Equal(0, run.Added);
        Assert.False(run.Paused);
    }

    [Fact]
    public void An_ordinary_or_strict_recipe_keeps_its_original_shortage_path()
    {
        Assert.False(SpaceCraft.ReturnOnShortage(false, null));
        Assert.False(SpaceCraft.ReturnOnShortage(true, _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void A_due_timed_batch_and_its_materials_stay_ahead_of_a_recipe_that_could_free_space()
    {
        var seller = new SaleVisit();
        var worker = new Worker { Room = new(7, 5, null) };
        worker.Facts[Cane.Id] = Needs([], [TimedLog], stack: 900);
        worker.Facts[File.Id] = Needs([Ore], stack: 901);
        var run = new LogSession(worker, [Cane, File, Saw], 5000, sales: seller);
        Frames(run, Now);
        worker.HandBack = (Now.AddMinutes(61), [TimedLog]);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        worker.Facts[Saw.Id] = Needs([]) with { SpaceGain = 2 };
        Frames(run, Now.AddMinutes(56), sell: true, free: 7);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(57), sell: true, free: 7);
        Assert.Contains(Cane.Id, worker.Batches.Last().Ids);
        Assert.Equal(0, seller.Visits);
    }
}
