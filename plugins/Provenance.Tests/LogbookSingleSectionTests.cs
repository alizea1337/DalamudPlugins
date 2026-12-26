using System;
using System.Linq;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>The Gathering Log and the Fish Guide go ten levels at a time too, one entry after the other.</summary>
public partial class LogbookSessionTests
{
    private static readonly LogEntry Quartz = new(4, 203, 16, 12, "Quartz");
    private static readonly LogEntry Mythril = new(5, 204, 16, 25, "Mythril Ore");

    private static LogSession InSections(Worker worker, SaleVisit seller, params LogEntry[] entries)
        => new(worker, entries, 5000, rankAfterTravel: true, sales: seller);

    private static void Go(LogSession run, DateTimeOffset now, bool sell = true, int free = 100, DateTimeOffset? until = null)
    {
        for (var i = 0; i < 8; i++) run.Tick(now, 134, until, sellOutputs: sell, freeSlots: free);
    }

    private static void Complete(Worker worker) => worker.Credit[worker.Starts[^1].Id] = worker.Finished = true;

    private static void EndVisit(SaleVisit seller) => seller.Finished = seller.Available = true;

    [Fact]
    public void Single_entries_finish_a_section_before_a_nearer_one_of_the_next_and_sell_after_each()
    {
        var worker = new Worker { InSections = true, Routes = { [Near.Id] = new(50), [Far.Id] = new(90), [Quartz.Id] = new(0) } };
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Quartz, Far, Near);
        Go(run, Now);
        Complete(worker);
        Go(run, Now.AddMinutes(1));
        Assert.Equal(new[] { Near.Id, Far.Id }, worker.Starts.Select(s => s.Id));
        Assert.Equal(0, seller.Visits); // the section isn't over yet

        Complete(worker);
        Go(run, Now.AddMinutes(2));
        Assert.Equal((0, true), Assert.Single(seller.Asked)); // nothing is kept for the Crafting Log
        Assert.Equal(2, worker.Starts.Count);
        Assert.Contains("Levels 1 to 10 are done for now.", run.TakeNotes());

        EndVisit(seller);
        Go(run, Now.AddMinutes(3));
        Assert.Equal(Quartz.Id, worker.Starts[^1].Id);
        Complete(worker);
        Go(run, Now.AddMinutes(4));
        Assert.Equal(2, seller.Visits); // the last section too
        EndVisit(seller);
        Go(run, Now.AddMinutes(5));
        Assert.False(run.Active);
        Assert.Equal(2, seller.Visits);
    }

    [Fact]
    public void Low_bags_keep_nothing_for_the_crafting_log_either()
    {
        var worker = new Worker { InSections = true };
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Near, Far);
        Go(run, Now);
        Complete(worker);
        Go(run, Now.AddMinutes(1), free: 5);
        Assert.Equal((0, false), Assert.Single(seller.Asked));
    }

    [Fact]
    public void Entries_waiting_for_their_window_hold_no_section_up_and_cause_no_trip_to_the_shop_each()
    {
        var worker = new Worker
        {
            InSections = true,
            Routes = { [Far.Id] = new(OpensAt: Now.AddHours(1)), [Quartz.Id] = new(OpensAt: Now.AddHours(2)), [Mythril.Id] = new(0) },
        };
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Near, Far, Quartz, Mythril);
        Go(run, Now);
        Complete(worker);
        Go(run, Now.AddMinutes(1));
        Assert.Equal(1, seller.Visits);
        EndVisit(seller);
        Go(run, Now.AddMinutes(2));
        Assert.Equal(Mythril.Id, worker.Starts[^1].Id);
        Complete(worker);
        Go(run, Now.AddMinutes(3));
        Assert.Equal(2, seller.Visits);
        EndVisit(seller);
        Go(run, Now.AddMinutes(4));
        Assert.StartsWith("Waiting for Tin Ore.", run.Status);

        // Two windows are left. What the first gives waits for the second, then all of it is sold.
        Go(run, Now.AddHours(1));
        Assert.Equal(Far.Id, worker.Starts[^1].Id);
        Complete(worker);
        Go(run, Now.AddHours(1).AddMinutes(1));
        Assert.StartsWith("Waiting for Quartz.", run.Status);
        Assert.Equal(2, seller.Visits);
        Go(run, Now.AddHours(2));
        Complete(worker);
        Go(run, Now.AddHours(2).AddMinutes(1));
        Assert.Equal(3, seller.Visits);
        EndVisit(seller);
        Go(run, Now.AddHours(2).AddMinutes(2));
        Assert.False(run.Active);
    }

    [Fact]
    public void A_window_beyond_the_run_time_limit_does_not_keep_the_last_catch_from_being_sold()
    {
        var worker = new Worker
        {
            InSections = true, Routes = { [Far.Id] = new(OpensAt: Now.AddHours(1)), [Quartz.Id] = new(OpensAt: Now.AddHours(9)) },
        };
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Near, Far, Quartz);
        var until = Now.AddHours(3);
        Go(run, Now, until: until);
        Complete(worker);
        Go(run, Now.AddMinutes(1), until: until);
        Assert.Equal(1, seller.Visits);
        EndVisit(seller);
        Go(run, Now.AddMinutes(2), until: until);
        Go(run, Now.AddHours(1), until: until);
        Assert.Equal(Far.Id, worker.Starts[^1].Id);
        Complete(worker);
        Go(run, Now.AddHours(1).AddMinutes(1), until: until);
        Assert.Equal(2, seller.Visits);
        EndVisit(seller);
        Go(run, Now.AddHours(1).AddMinutes(2), until: until);
        Assert.True(run.Paused);
        Assert.Equal(2, seller.Visits);
    }

    [Fact]
    public void An_interrupted_section_sale_of_single_entries_starts_again_after_a_resume()
    {
        var worker = new Worker { InSections = true };
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Near);
        Go(run, Now);
        Complete(worker);
        Go(run, Now.AddMinutes(1));
        run.Pause(Now.AddMinutes(2));
        Assert.True(run.Paused);
        seller.Available = true;
        run.Resume(Now.AddMinutes(3));
        Go(run, Now.AddMinutes(3));
        Assert.Equal(2, seller.Visits);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_interrupted_section_sale_is_made_up_for_while_a_window_is_pending(bool pause)
    {
        var worker = new Worker { InSections = true, Routes = { [Far.Id] = new(OpensAt: Now.AddHours(1)) } };
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Near, Far, Quartz);
        Go(run, Now);
        Complete(worker);
        Go(run, Now.AddMinutes(1));
        if (pause) run.Pause(Now.AddMinutes(2));
        else seller.Failure = "Could not reach a merchant.";
        Go(run, Now.AddMinutes(2));
        Assert.True(run.Paused);
        seller.Failure = null;
        seller.Available = true;
        run.Resume(Now.AddMinutes(3));
        Go(run, Now.AddMinutes(3));
        Assert.Equal(2, seller.Visits);
        Assert.Single(worker.Starts);
        EndVisit(seller);
        Go(run, Now.AddMinutes(4));
        Assert.Equal(2, seller.Visits);
        Assert.Equal(Quartz.Id, worker.Starts[^1].Id);
    }

    [Fact]
    public void The_last_late_entry_is_sold_with_the_section_that_follows()
    {
        var worker = new Worker { InSections = true, Routes = { [Far.Id] = new(OpensAt: Now.AddMinutes(5)) } };
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Near, Far, Quartz);
        Go(run, Now);
        Complete(worker);
        Go(run, Now.AddMinutes(1));
        EndVisit(seller);
        Go(run, Now.AddMinutes(6)); // the window opened during the sale
        Assert.Equal(Far.Id, worker.Starts[^1].Id);
        Complete(worker);
        Go(run, Now.AddMinutes(7));
        Assert.Equal(Quartz.Id, worker.Starts[^1].Id);
        Assert.Equal(1, seller.Visits);
        Complete(worker);
        Go(run, Now.AddMinutes(8));
        Assert.Equal(2, seller.Visits);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void No_section_sale_for_the_hunting_log_or_with_selling_off(bool sections, bool sell)
    {
        var worker = new Worker { InSections = sections };
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Near, Quartz);
        Go(run, Now, sell);
        Complete(worker);
        Go(run, Now.AddMinutes(1), sell);
        Assert.Equal(Quartz.Id, worker.Starts[^1].Id);
        Complete(worker);
        Go(run, Now.AddMinutes(2), sell);
        Assert.Equal(0, seller.Visits);
        Assert.False(run.Active);
    }
}
