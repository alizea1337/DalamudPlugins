using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>The crafting log works through ten levels at a time and sells what is left over after each.</summary>
public partial class LogbookBatchSessionTests
{
    private static readonly LogEntry Club = new(31, 331, 9, 1, "Copper Club");
    private static readonly LogEntry Ring = new(32, 332, 14, 10, "Copper Ring");
    private static readonly LogEntry Axe = new(33, 333, 9, 11, "Bronze Axe");
    private static readonly LogEntry Brush = new(34, 334, 8, 20, "Ash Brush");

    private static LogSession Selling(Worker worker, SaleVisit seller, params LogEntry[] entries)
        => new(worker, entries, 5000, sales: seller);

    /// <summary>The game records the whole batch and the worker is done with it.</summary>
    private static void Complete(Worker worker)
    {
        foreach (var id in worker.Batches[^1].Ids) worker.Credit[id] = true;
        worker.Finished = true;
    }

    private static void EndVisit(SaleVisit seller, bool more = true)
    {
        seller.Finished = true;
        seller.Available = more;
    }

    [Theory]
    [InlineData(1, 1, 10)]
    [InlineData(10, 1, 10)]
    [InlineData(11, 11, 20)]
    [InlineData(50, 41, 50)]
    [InlineData(100, 91, 100)]
    [InlineData(0, 1, 10)]
    public void A_section_is_ten_levels(int level, int from, int to)
        => Assert.Equal((from, to), LogSection.Levels(LogSection.Of(level)));

    [Fact]
    public void All_jobs_finish_a_section_before_the_next_one_whatever_is_cheapest()
    {
        var worker = new Worker { Cost = { [Brush.Id] = 0, [Axe.Id] = 1, [File.Id] = 2, [Club.Id] = 90, [Ring.Id] = 91 } };
        var run = Make(worker, File, Brush, Axe, Ring, Club);
        Frames(run, Now);
        Assert.Equal(Ids(Club, Ring), worker.Batches[0].Ids);
        Complete(worker);
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Ids(Brush, Axe), worker.Batches[1].Ids);
        Complete(worker);
        Frames(run, Now.AddMinutes(2));
        Assert.Equal(Ids(File), worker.Batches[2].Ids);
        Assert.Contains("Levels 1 to 10 are done for now.", run.TakeNotes());
    }

    [Fact]
    public void Leftovers_are_sold_once_after_each_section_with_plenty_of_bag_space()
    {
        var worker = new Worker();
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club, Ring, Axe);
        Frames(run, Now, sell: true, free: 100);
        Assert.Equal(0, seller.Visits); // nothing made yet

        Complete(worker);
        Frames(run, Now.AddMinutes(1), sell: true, free: 100);
        var (keepFor, everything) = Assert.Single(seller.Asked);
        Assert.Empty(keepFor!); // materials for the next section aren't kept
        Assert.True(everything);
        Assert.Single(worker.Batches); // the next section waits for the sale

        EndVisit(seller);
        Frames(run, Now.AddMinutes(2), sell: true, free: 100);
        Assert.Equal(Ids(Axe), worker.Batches[1].Ids);
        Assert.Equal(1, seller.Visits);

        Complete(worker);
        Frames(run, Now.AddMinutes(3), sell: true, free: 100);
        Assert.Equal(2, seller.Visits); // the last section too
        EndVisit(seller);
        Frames(run, Now.AddMinutes(4), sell: true, free: 100);
        Assert.False(run.Active);
        Assert.Equal(2, seller.Visits);
        Assert.Equal(3, run.Added);
    }

    [Fact]
    public void Low_bags_between_two_sections_sell_without_the_next_ones_materials()
    {
        // Kept there, they would cause a second visit straight after this one.
        var worker = new Worker();
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club, Axe);
        Frames(run, Now, sell: true, free: 100);
        Complete(worker);
        Frames(run, Now.AddMinutes(1), sell: true, free: 5);
        Assert.Empty(Assert.Single(seller.Asked).KeepFor!);
    }

    [Fact]
    public void The_materials_of_a_recipe_left_out_are_leftovers()
    {
        var worker = new Worker();
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club, Ring, Axe);
        Frames(run, Now, sell: true, free: 100);
        worker.Left[Ring.Id] = "Not enough gil";
        worker.Credit[Club.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(1), sell: true, free: 100);
        Assert.Empty(Assert.Single(seller.Asked).KeepFor!);
    }

    [Fact]
    public void A_section_of_more_than_one_batch_is_sold_after_its_last()
    {
        var worker = new Worker();
        var seller = new SaleVisit();
        var tools = Tools(12);
        var run = Selling(worker, seller, [.. tools, File]);
        Frames(run, Now, sell: true, free: 100);
        Complete(worker);
        Frames(run, Now.AddMinutes(1), sell: true, free: 100);
        Assert.Equal(Ids(tools[10..]), worker.Batches[1].Ids);
        Assert.Equal(0, seller.Visits);
        Complete(worker);
        Frames(run, Now.AddMinutes(2), sell: true, free: 100);
        Assert.Equal(1, seller.Visits);
    }

    [Fact]
    public void With_selling_off_the_sections_follow_each_other_without_a_shop()
    {
        var worker = new Worker();
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club, Axe);
        Frames(run, Now, sell: false, free: 100);
        Complete(worker);
        Frames(run, Now.AddMinutes(1), sell: false, free: 100);
        Assert.Equal(0, seller.Visits);
        Assert.Equal(Ids(Axe), worker.Batches[1].Ids);
    }

    [Fact]
    public void A_closed_timed_node_holds_no_section_up_and_its_materials_are_kept()
    {
        // The ring waits for a timed node: the run sells, goes on with the next section and comes back for it.
        var worker = new Worker();
        worker.Facts[Ring.Id] = Needs([], [TimedLog]);
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club, Ring, Axe);
        Frames(run, Now, sell: true, free: 100);
        Assert.True(worker.Batches[0].HandBack);
        worker.Credit[Club.Id] = true;
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1), sell: true, free: 100);
        Assert.Equal(Ids(Ring), Assert.Single(seller.Asked).KeepFor);

        EndVisit(seller);
        Frames(run, Now.AddMinutes(2), sell: true, free: 100);
        Assert.Equal(Ids(Axe), worker.Batches[1].Ids);
        Frames(run, Now.AddMinutes(56), sell: true, free: 100);
        Assert.True(worker.Stopping);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(57), sell: true, free: 100);
        Assert.Equal(Ids(Ring), worker.Batches[2].Ids);
        Assert.Equal(1, seller.Visits); // the axe's section isn't over yet

        Complete(worker);
        Frames(run, Now.AddMinutes(62), sell: true, free: 100);
        Assert.Equal(Ids(Axe), worker.Batches[3].Ids);
        Complete(worker);
        Frames(run, Now.AddMinutes(63), sell: true, free: 100);
        Assert.Equal(2, seller.Visits);
        Assert.Empty(seller.Asked[1].KeepFor!);
    }

    [Fact]
    public void What_a_late_timed_entry_leaves_is_sold_too()
    {
        var worker = new Worker();
        worker.Facts[Ring.Id] = Needs([], [TimedLog]);
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club, Ring, Axe);
        Frames(run, Now, sell: true, free: 100);
        worker.Credit[Club.Id] = worker.Finished = true;
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        Frames(run, Now.AddMinutes(1), sell: true, free: 100);
        EndVisit(seller);
        Frames(run, Now.AddMinutes(2), sell: true, free: 100);
        Complete(worker); // the axe: only the ring is left now
        Frames(run, Now.AddMinutes(3), sell: true, free: 100);
        Assert.Equal(2, seller.Visits);
        EndVisit(seller);
        Frames(run, Now.AddMinutes(4), sell: true, free: 100);
        Assert.StartsWith("Waiting for Copper Ring.", run.Status);
        Frames(run, Now.AddMinutes(56), sell: true, free: 100);
        Complete(worker);
        Frames(run, Now.AddMinutes(62), sell: true, free: 100);
        Assert.Equal(3, seller.Visits);
        EndVisit(seller);
        Frames(run, Now.AddMinutes(63), sell: true, free: 100);
        Assert.False(run.Active);
    }

    [Fact]
    public void A_node_that_opens_between_two_sections_does_not_start_the_next_one()
    {
        // The ring's node falls due while the first section is being sold. What the next section gathers later must not
        // go to the shop halfway through it.
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null) }; // one new stack: one entry each
        worker.Facts[Club.Id] = Needs([Ore], stack: 900);
        worker.Facts[Ring.Id] = Needs([], [TimedLog], stack: 901);
        worker.Facts[Axe.Id] = Needs([], stack: 902);
        worker.Facts[Brush.Id] = Needs([Ore], stack: 903);
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club, Ring, Axe, Brush);
        Frames(run, Now, sell: true, free: 100);
        Complete(worker);
        Frames(run, Now.AddMinutes(1), sell: true, free: 100);
        Assert.Equal(Ids(Ring), worker.Batches[1].Ids);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2), sell: true, free: 100);
        Assert.Equal(1, seller.Visits);
        worker.Room = new LogBatchLimits(100, 5, null);
        EndVisit(seller);
        Frames(run, Now.AddMinutes(57), sell: true, free: 100);
        Assert.Equal(Ids(Ring), worker.Batches[2].Ids); // alone, although the axe could be made at once
        Complete(worker);
        Frames(run, Now.AddMinutes(62), sell: true, free: 100);
        EndVisit(seller);
        Frames(run, Now.AddMinutes(63), sell: true, free: 100);
        Assert.Equal(Ids(Brush, Axe), worker.Batches[3].Ids);
        Assert.Equal(2, seller.Visits);
    }

    [Fact]
    public void Entries_held_back_for_a_parked_node_keep_their_materials_too()
    {
        // The ring waits for the node; the club needs the same item and joins it later, so it is never parked itself.
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null), Cost = { [Ring.Id] = 0 } };
        worker.Facts[Ring.Id] = Needs([], [TimedLog], stack: 901);
        worker.Facts[Club.Id] = Needs([], [TimedLog], stack: 902);
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club, Ring, Axe);
        Frames(run, Now, sell: true, free: 100);
        Assert.Equal(Ids(Ring), worker.Batches[0].Ids);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1), sell: true, free: 100);
        Assert.Equal(Ids(Club, Ring), Assert.Single(seller.Asked).KeepFor);
        EndVisit(seller);
        Frames(run, Now.AddMinutes(2), sell: true, free: 100);
        Assert.Equal(Ids(Axe), worker.Batches[1].Ids);
        Complete(worker);
        Frames(run, Now.AddMinutes(3), sell: true, free: 100);
        Assert.Equal(2, seller.Visits); // also with nothing left to do but wait
        Assert.Equal(Ids(Club, Ring), seller.Asked[1].KeepFor);

        // The node opens after the last section's sale: both go to it, and nothing is sold before both are made.
        EndVisit(seller);
        worker.Room = new LogBatchLimits(100, 5, null);
        Frames(run, Now.AddMinutes(56), sell: true, free: 100);
        Assert.Equal(Ids(Club, Ring).Order(), worker.Batches[2].Ids.Order());
        worker.Credit[Ring.Id] = worker.Finished = true;
        worker.Left[Club.Id] = "missing log";
        worker.ShortAfterCraft = Ids(Club);
        Frames(run, Now.AddMinutes(62), sell: true, free: 100);
        Assert.Equal(2, seller.Visits);
        Assert.Equal(Ids(Club), worker.Batches[3].Ids);
    }

    [Fact]
    public void An_entry_that_did_not_fit_the_trip_to_the_node_is_made_before_the_next_sale()
    {
        var worker = new Worker { Room = new LogBatchLimits(100, 5, null) };
        worker.Facts[Club.Id] = Needs([], [TimedLog], stack: 901);
        worker.Facts[Ring.Id] = Needs([], [TimedLog], stack: 902);
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club, Ring, Axe);
        Frames(run, Now, sell: true, free: 100);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1), sell: true, free: 100);
        EndVisit(seller);
        Frames(run, Now.AddMinutes(2), sell: true, free: 100);
        Complete(worker);
        Frames(run, Now.AddMinutes(3), sell: true, free: 100);
        EndVisit(seller);
        Assert.Equal(2, seller.Visits);

        worker.Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null); // room for one of the two
        Frames(run, Now.AddMinutes(56), sell: true, free: 100);
        Assert.Equal(Ids(Club), worker.Batches[2].Ids);
        Complete(worker);
        Frames(run, Now.AddMinutes(62), sell: true, free: 100);
        Assert.Equal(2, seller.Visits);
        Assert.Equal(Ids(Ring), worker.Batches[3].Ids);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_sale_that_was_paused_or_failed_starts_again_after_a_resume(bool pause)
    {
        var worker = new Worker();
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club);
        Frames(run, Now, sell: true, free: 100);
        Complete(worker);
        Frames(run, Now.AddMinutes(1), sell: true, free: 100);
        Assert.Equal(1, seller.Visits);
        if (pause) run.Pause(Now.AddMinutes(2));
        else seller.Failure = "Could not reach a merchant.";
        Frames(run, Now.AddMinutes(2), sell: true, free: 100);
        Assert.True(run.Paused);
        seller.Failure = null;
        seller.Available = true;
        run.Resume(Now.AddMinutes(3));
        Frames(run, Now.AddMinutes(3), sell: true, free: 100);
        Assert.Equal(2, seller.Visits);
        EndVisit(seller);
        Frames(run, Now.AddMinutes(4), sell: true, free: 100);
        Assert.False(run.Active);
    }

    [Fact]
    public void Going_back_to_lower_levels_keeps_what_the_section_under_way_needs()
    {
        // The club could not be made at first. After a resume it goes before the higher levels already begun.
        var worker = new Worker { Blocked = { [Club.Id] = "Needs BSM level 1." }, Room = new LogBatchLimits(7, 5, null) };
        worker.Facts[Axe.Id] = Needs([Ore], stack: 900);
        worker.Facts[Brush.Id] = Needs([Ore], stack: 901);
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club, Axe, Brush);
        Frames(run, Now, sell: true, free: 100);
        run.Pause(Now.AddMinutes(1));
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1), sell: true, free: 100);
        worker.Blocked.Clear();
        run.Resume(Now.AddMinutes(2));
        Frames(run, Now.AddMinutes(2), sell: true, free: 100);
        Assert.Equal(Ids(Club), worker.Batches[1].Ids);
        Complete(worker);
        Frames(run, Now.AddMinutes(3), sell: true, free: 100);
        Assert.Equal(0, seller.Visits);
        Assert.Equal(3, worker.Batches.Count);
    }

    [Fact]
    public void Low_bags_in_the_middle_of_a_section_keep_what_the_rest_of_it_needs()
    {
        var worker = new Worker();
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club, Ring, Axe);
        Frames(run, Now, sell: true, free: 100);
        worker.Credit[Club.Id] = true;
        run.Tick(Now.AddMinutes(1), 134, securityStop: "Bag reserve", sellOutputs: true, freeSlots: 2);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2), securityStop: "Bag reserve", sell: true, free: 2);
        var (keepFor, everything) = Assert.Single(seller.Asked);
        Assert.Equal(Ids(Ring), keepFor);
        Assert.False(everything);
    }

    [Fact]
    public void Low_bags_at_the_start_keep_what_the_first_section_needs()
    {
        var seller = new SaleVisit();
        var run = Selling(new Worker(), seller, Axe, Ring, Club);
        Frames(run, Now, sell: true, free: 5);
        Assert.Equal(Ids(Club, Ring), Assert.Single(seller.Asked).KeepFor);
    }

    [Fact]
    public void A_failed_sale_before_the_first_section_still_keeps_its_materials_after_a_resume()
    {
        var seller = new SaleVisit();
        var run = Selling(new Worker(), seller, Ring, Club);
        Frames(run, Now, sell: true, free: 5);
        seller.Failure = "Could not reach a merchant.";
        Frames(run, Now.AddMinutes(1), sell: true, free: 5);
        Assert.True(run.Paused);
        seller.Failure = null;
        seller.Available = true;
        run.Resume(Now.AddMinutes(2));
        Frames(run, Now.AddMinutes(2), sell: true, free: 5);
        Assert.Equal(2, seller.Visits);
        Assert.Equal(Ids(Club, Ring), seller.Asked[1].KeepFor);
        Assert.False(seller.Asked[1].Everything);
    }

    [Fact]
    public void Full_bags_with_nothing_to_sell_still_stop_the_run()
    {
        var worker = new Worker();
        var run = Selling(worker, new SaleVisit { Available = false }, Club, Ring);
        Frames(run, Now, securityStop: "Bag reserve", sell: true, free: 2);
        Assert.False(run.Active);
        Assert.Equal("Bag reserve", run.Status);
        Assert.Empty(worker.Batches);
    }

    [Fact]
    public void Entries_retried_alone_finish_before_their_section_is_sold()
    {
        var worker = new Worker();
        var seller = new SaleVisit();
        var run = Selling(worker, seller, Club, Ring, Axe);
        Frames(run, Now, sell: true, free: 100);
        worker.Failure = "The run could not buy Iron Ore.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1), sell: true, free: 100);
        Assert.Equal(Ids(Club), worker.Batches[1].Ids);
        Complete(worker);
        Frames(run, Now.AddMinutes(2), sell: true, free: 100);
        Assert.Equal(Ids(Ring), worker.Batches[2].Ids);
        Assert.Equal(0, seller.Visits);
        Complete(worker);
        Frames(run, Now.AddMinutes(3), sell: true, free: 100);
        Assert.Equal(1, seller.Visits);
    }
}
