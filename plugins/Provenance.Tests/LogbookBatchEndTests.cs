using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>What the session does with a batch's entries once it is over, and with the minutes before a node it goes back for.</summary>
public partial class LogbookBatchSessionTests
{
    private const string NoGil = "The run could not buy Iron Ore.";

    private static void Fail(Worker worker, string why, params LogEntry[] blamed)
    {
        worker.Failure = why;
        worker.FailedFor = Ids(blamed);
        worker.Finished = true;
    }

    [Fact]
    public void An_entry_that_fails_on_its_second_visit_is_named_and_the_log_is_not_called_complete()
    {
        var (worker, run) = HandedBackForTheCane();
        worker.Credit[File.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(10));
        Frames(run, Now.AddMinutes(56));
        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);

        Fail(worker, "No way to the node.");
        Frames(run, Now.AddMinutes(57));

        Assert.True(run.Paused);
        Assert.Equal("Elder Cane — No way to the node.", run.Status);
    }

    [Fact]
    public void A_failure_two_entries_shared_leaves_out_only_the_entries_of_their_kind()
    {
        // The first three buy the same ore; everything the cane takes is in the bags.
        var worker = new Worker { Facts = { [Cane.Id] = Needs([]) } };
        var run = Make(worker, File, Saw, Pick, Cane);
        Frames(run, Now);
        for (var minute = 1; minute <= 3; minute++)
        {
            Fail(worker, NoGil);
            Frames(run, Now.AddMinutes(minute));
        }

        Assert.Equal(new[] { Ids(File), Ids(Saw), Ids(Cane) }, worker.Batches.Skip(1).Select(b => b.Ids));
        Assert.Contains(run.TakeNotes(), n => n == $"Iron Pick left out: {NoGil}");
    }

    [Fact]
    public void A_later_batch_gets_its_own_tries_whatever_failed_twice_before()
    {
        var tools = Tools(13);
        var worker = new Worker();
        var run = Make(worker, tools);
        Frames(run, Now);
        // The first ten fail together, then twice alone: the other eight are left out.
        for (var minute = 1; minute <= 3; minute++)
        {
            Fail(worker, NoGil);
            for (var i = 0; i < 3; i++) Frames(run, Now.AddMinutes(minute));
        }
        Assert.Equal(Ids(tools[10..]), worker.Batches[^1].Ids);

        Fail(worker, "Something else.");
        Frames(run, Now.AddMinutes(4));

        Assert.Equal(Ids(tools[10]), worker.Batches[^1].Ids);
    }

    [Fact]
    public void An_entry_just_made_waits_for_its_record_when_the_rest_of_the_batch_failed()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw);
        Frames(run, Now);
        worker.Made = Ids(File);
        Fail(worker, NoGil, Saw);
        Frames(run, Now.AddMinutes(1));
        Assert.Single(worker.Batches);
        Assert.Equal("Checking the log for Iron File", run.Status);

        worker.Credit[File.Id] = true; // the game's record comes a moment later
        Frames(run, Now.AddMinutes(1).AddSeconds(3));

        Assert.Equal([File], run.TakeRecorded());
        Assert.Single(worker.Batches); // never made a second time
        Assert.Contains(run.TakeNotes(), n => n == $"Iron Saw left out: {NoGil}");
    }

    [Fact]
    public void An_entry_made_without_a_record_is_not_made_again()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw);
        Frames(run, Now);
        worker.Made = Ids(File);
        Fail(worker, NoGil, Saw);
        Frames(run, Now.AddMinutes(1));
        Frames(run, Now.AddMinutes(1).AddSeconds(9));

        Assert.Single(worker.Batches);
        Assert.True(run.Paused);
        Assert.Equal("Iron File — The game did not confirm this log entry. Check it before retrying.", run.Status);
    }

    [Fact]
    public void A_pause_does_not_wait_for_the_record_of_what_was_just_made()
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw);
        Frames(run, Now);
        worker.Made = Ids(File);
        run.Pause(Now.AddMinutes(1));
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));

        Assert.True(run.Paused);
    }

    [Theory]
    [InlineData(false, false, true)] // the bags hold enough for both
    [InlineData(true, false, false)] // what covers either alone doesn't cover both: more would have to be fetched first
    [InlineData(false, true, false)]
    public void What_goes_along_to_a_node_needs_nothing_fetched_before_it(bool moreOre, bool fromRetainers, bool along)
    {
        var worker = new Worker { Facts = { [Cane.Id] = Needs([], [TimedLog]), [File.Id] = Needs([Ore]) } };
        var run = Make(worker, Cane, File);
        Frames(run, Now);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Ids(File), worker.Batches[1].Ids);
        Frames(run, Now.AddMinutes(56));
        Assert.True(worker.Stopping);

        worker.Facts[File.Id] = Needs([]);
        worker.Combined = Needs(moreOre ? [Ore] : [], [TimedLog]) with { FromRetainers = fromRetainers };
        worker.Finished = true;
        Frames(run, Now.AddMinutes(57));

        Assert.Equal(along ? Ids(File, Cane) : Ids(Cane), worker.Batches[2].Ids);
    }

    [Fact]
    public void The_sale_after_a_section_comes_after_a_node_that_is_about_to_open()
    {
        var seller = new SaleVisit();
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null) };
        worker.Facts[Cane.Id] = Needs([], [TimedLog], stack: 900);
        worker.Facts[File.Id] = Needs([Ore], stack: 901);
        var next = new LogEntry(40, 340, 9, 31, "Yew Wand");
        var run = new LogSession(worker, [Cane, File, next], 5000, sales: seller);
        Frames(run, Now, sell: true, free: 100);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1), sell: true, free: 100);
        worker.Credit[File.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(54), sell: true, free: 100); // back for the cane at 0:56

        Assert.Equal(0, seller.Visits);
        Assert.Equal(2, worker.Batches.Count);
        Assert.StartsWith("Waiting for Elder Cane. The next window opens at ", run.Status);

        Frames(run, Now.AddMinutes(56), sell: true, free: 100);
        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);
        worker.Credit[Cane.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(63), sell: true, free: 100);

        Assert.Equal(1, seller.Visits);
    }

    [Fact]
    public void Before_a_wait_every_section_gets_the_rest_it_needs()
    {
        // The saw needs a log and the closed node's; the wand of the next ten levels only the closed node's.
        var wand = new LogEntry(40, 340, 9, 31, "Yew Wand");
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null) };
        worker.Facts[Cane.Id] = Needs([], [TimedLog], stack: 900);
        worker.Facts[File.Id] = Needs([Ore], stack: 901);
        worker.Facts[Saw.Id] = Needs([Log], [TimedLog], stack: 902);
        worker.Facts[wand.Id] = Needs([], [TimedLog], stack: 903);
        var run = Make(worker, Cane, File, Saw, wand);
        Frames(run, Now);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Ids(File), worker.Batches[1].Ids);
        worker.Room = new LogBatchLimits(FreeSlots: 8, Reserve: 5, GilLeft: null); // one slot stays free for the cane
        worker.Credit[File.Id] = worker.Finished = true;
        for (var i = 0; i < 3; i++) Frames(run, Now.AddMinutes(10));

        Assert.Equal(3, worker.Batches.Count);
        Assert.Equal(Ids(Saw), worker.Batches[2].Ids);
        Assert.True(worker.Batches[2].HandBack);

        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        for (var i = 0; i < 3; i++) Frames(run, Now.AddMinutes(15));

        Assert.Equal(3, worker.Batches.Count);
        Assert.StartsWith("Waiting for ", run.Status);
    }

    [Fact]
    public void The_rest_is_not_got_when_the_bags_would_have_no_room_left_for_the_group()
    {
        // What it brings stays in the bags until the node opens, and full bags end the whole run.
        var saplings = new LogEntry(6, 304, 9, 31, "Elder Saplings");
        var (worker, run) = HandedBackForTheCane(others: saplings);
        worker.Credit[File.Id] = worker.Finished = true;
        for (var i = 0; i < 3; i++) Frames(run, Now.AddMinutes(10));

        Assert.Equal(2, worker.Batches.Count);
        Assert.StartsWith("Waiting for ", run.Status);
    }

    [Fact]
    public void The_rest_that_is_with_a_retainer_is_fetched_before_the_wait()
    {
        var saplings = new LogEntry(6, 304, 9, 31, "Elder Saplings");
        var (worker, run) = HandedBackForTheCane(others: saplings);
        worker.Facts[saplings.Id] = Needs([], [TimedLog], stack: 902) with { FromRetainers = true };
        worker.Room = new LogBatchLimits(FreeSlots: 8, Reserve: 5, GilLeft: null);
        worker.Credit[File.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(10));

        Assert.Equal(Ids(saplings), worker.Batches[2].Ids);
    }

    [Fact]
    public void An_entry_whose_node_was_used_up_is_work_to_turn_to_while_another_waits_for_its_window()
    {
        var wand = new LogEntry(40, 340, 9, 31, "Yew Wand");
        var worker = new Worker { Facts = { [File.Id] = Needs([Hardsilver]), [wand.Id] = Needs([], [TimedLog]) } };
        var run = Make(worker, File, wand);
        Frames(run, Now);
        NodeUsedUp(worker, File);
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Ids(wand), worker.Batches[1].Ids);
        Assert.True(worker.Batches[1].HandBack);

        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(2));
        Frames(run, Now.AddMinutes(1) + LogNodeRest.Rest);

        Assert.Equal(Ids(File), worker.Batches[2].Ids);
    }

    [Fact]
    public void An_entry_whose_node_was_used_up_does_not_wait_for_the_timed_node_of_the_others()
    {
        var worker = new Worker { Facts = { [File.Id] = Needs([Hardsilver]), [Cane.Id] = Needs([], [TimedLog]) }, UsedUp = [Hardsilver] };
        var run = Make(worker, File, Cane);
        Frames(run, Now);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        Assert.Single(worker.Batches);
        Assert.Contains(run.TakeNotes(), n => n.StartsWith("Only closed timed nodes left for Elder Cane;"));

        Frames(run, Now.AddMinutes(1) + LogNodeRest.Rest);

        Assert.Equal(Ids(File), worker.Batches[1].Ids);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_was_made_just_before_a_pause_is_not_made_again_after_it(bool whileConfirming)
    {
        var worker = new Worker();
        var run = Make(worker, File, Saw);
        Frames(run, Now);
        worker.Made = Ids(File);
        worker.Credit[Saw.Id] = whileConfirming;
        if (whileConfirming)
        {
            worker.Finished = true;
            Frames(run, Now.AddMinutes(1));
        }
        run.Pause(Now.AddMinutes(1));
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        Assert.True(run.Paused);

        run.Resume(Now.AddMinutes(1).AddSeconds(1));
        Frames(run, Now.AddMinutes(1).AddSeconds(1));
        Assert.Single(worker.Batches);
        Assert.Equal("Checking the log for Iron File", run.Status);

        worker.Credit[File.Id] = true; // the game's record comes a moment later
        Frames(run, Now.AddMinutes(1).AddSeconds(3));

        Assert.Contains(File, run.TakeRecorded());
        Assert.DoesNotContain(worker.Batches.Skip(1), b => b.Ids.Contains(File.Id));
    }

    [Fact]
    public void A_failure_on_the_way_to_a_retainer_leaves_out_nothing_that_is_ready_to_craft()
    {
        var atBell = Needs([]) with { FromRetainers = true };
        var worker = new Worker { Facts = { [File.Id] = atBell, [Saw.Id] = atBell, [Cane.Id] = Needs([]) } };
        var run = Make(worker, File, Saw, Cane);
        Frames(run, Now);
        for (var minute = 1; minute <= 3; minute++)
        {
            Fail(worker, "No way to the summoning bell.");
            Frames(run, Now.AddMinutes(minute));
        }

        Assert.Equal(Ids(Cane), worker.Batches[^1].Ids);
    }

    [Fact]
    public void Two_entries_that_go_back_for_a_node_together_bring_no_errand_that_neither_has_alone()
    {
        // The bags hold the ore for one of them: together they would shop first, and miss the opening.
        var saplings = new LogEntry(6, 304, 9, 30, "Elder Saplings");
        var worker = new Worker { Facts = { [Cane.Id] = Needs([], [TimedLog]), [saplings.Id] = Needs([], [TimedLog]), [File.Id] = Needs([Ore]) } };
        worker.Room = new LogBatchLimits(FreeSlots: 100, Reserve: 5, GilLeft: null);
        var run = Make(worker, Cane, saplings, File);
        Frames(run, Now);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Ids(File), worker.Batches[1].Ids);
        Frames(run, Now.AddMinutes(56));
        worker.Combined = Needs([Ore], [TimedLog]);
        worker.Credit[File.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(57));
        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);

        worker.Credit[Cane.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(62));
        Assert.Equal(Ids(saplings), worker.Batches[3].Ids);
    }

    [Fact]
    public void A_sale_for_a_little_more_room_waits_for_an_entry_whose_window_is_open()
    {
        var seller = new SaleVisit();
        var saplings = new LogEntry(6, 304, 9, 30, "Elder Saplings");
        var worker = new Worker { Room = new LogBatchLimits(FreeSlots: 8, Reserve: 5, GilLeft: null) };
        worker.Facts[Cane.Id] = Needs([], [TimedLog], stack: 900);
        worker.Facts[saplings.Id] = Needs([], [TimedLog], stack: 902);
        worker.Facts[File.Id] = Needs([Ore], stack: 901);
        var run = new LogSession(worker, [Cane, saplings, File], 5000, sales: seller);
        Frames(run, Now);
        worker.HandBack = (Now.AddMinutes(61), new[] { TimedLog });
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        worker.Room = new LogBatchLimits(FreeSlots: 7, Reserve: 5, GilLeft: null); // room for one new stack now
        Frames(run, Now.AddMinutes(56), sell: true, free: 8);
        worker.Finished = true;
        Frames(run, Now.AddMinutes(57), sell: true, free: 8);
        Assert.Equal(Ids(Cane), worker.Batches[2].Ids);

        worker.Credit[Cane.Id] = worker.Finished = true;
        Frames(run, Now.AddMinutes(62), sell: true, free: 8);

        Assert.Equal(0, seller.Visits);
        Assert.Equal(Ids(saplings), worker.Batches[3].Ids);
    }
}
