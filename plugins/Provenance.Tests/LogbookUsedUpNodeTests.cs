using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// 0.60.0 report: the one Hardsilver Ore node was used up by the first visit of each batch, and every recipe that needed more of the ore
/// was left out until a resume (13 of them), though the node was up again on each later visit.
/// </summary>
public partial class LogbookBatchSessionTests
{
    private const uint Hardsilver = 900, Other = 901;
    private const string NoNode = "Can't gather Hardsilver Ore: no node you can reach.";

    /// <summary>The batch used the ore's node up before it had enough; these entries still need some.</summary>
    private static void NodeUsedUp(Worker worker, params LogEntry[] shortOf)
    {
        worker.Failure = NoNode;
        worker.FailedFor = Ids(shortOf);
        worker.FailedItems = [Hardsilver];
        worker.TryAgain = [Hardsilver];
        worker.Finished = true;
    }

    [Fact]
    public void Entries_short_of_a_used_up_nodes_item_go_again_after_another_batch()
    {
        var worker = new Worker { Facts = { [File.Id] = Needs([Hardsilver]), [Saw.Id] = Needs([Hardsilver]), [Pick.Id] = Needs([Other]) } };
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        NodeUsedUp(worker, File, Saw);
        Frames(run, Now.AddMinutes(1));

        Assert.Equal(Ids(Pick), worker.Batches[1].Ids); // the others don't go straight back to the empty spot
        Assert.DoesNotContain(run.TakeNotes(), n => n.Contains("left out"));

        worker.Credit[Pick.Id] = true;
        worker.Finished = true;
        Frames(run, Now.AddMinutes(3));

        Assert.Equal(Ids(File, Saw), worker.Batches[2].Ids);
    }

    [Fact]
    public void With_nothing_else_to_do_it_waits_a_few_minutes_for_the_node_and_says_so()
    {
        var worker = new Worker { Facts = { [File.Id] = Needs([Hardsilver]) } };
        var run = Make(worker, File);
        Frames(run, Now);
        NodeUsedUp(worker, File);
        Frames(run, Now.AddMinutes(1));

        Assert.Single(worker.Batches);
        Assert.False(run.Paused);
        Assert.StartsWith("Couldn't get Iron File for now. Trying again at ", run.Status);

        Frames(run, Now.AddMinutes(1) + LogNodeRest.Rest);

        Assert.Equal(Ids(File), worker.Batches[1].Ids);
    }

    [Fact]
    public void A_node_that_never_comes_back_leaves_its_entries_out_after_three_tries()
    {
        var worker = new Worker { Facts = { [File.Id] = Needs([Hardsilver]) } };
        var run = Make(worker, File);
        var time = Now;
        Frames(run, time);
        for (var round = 1; round <= LogNodeRest.EmptyRounds; round++)
        {
            Assert.Equal(round, worker.Batches.Count);
            NodeUsedUp(worker, File);
            Frames(run, time = time.AddMinutes(1));
            Frames(run, time += LogNodeRest.Rest);
        }

        Assert.Equal(LogNodeRest.EmptyRounds, worker.Batches.Count);
        Assert.True(run.Paused);
        Assert.Contains(run.TakeNotes(), n => n == "Iron File left out: Can't gather Hardsilver Ore: no node you can reach.");
    }

    [Fact]
    public void Tries_that_get_an_entry_done_dont_count_towards_giving_up()
    {
        var tools = Tools(5);
        var worker = new Worker();
        foreach (var tool in tools) worker.Facts[tool.Id] = Needs([Hardsilver]);
        var run = Make(worker, tools);
        var time = Now;
        Frames(run, time);
        // Each visit gives enough for one more tool; five visits in all.
        foreach (var tool in tools[..^1])
        {
            worker.Credit[tool.Id] = true;
            NodeUsedUp(worker, tools.Where(t => t.Id > tool.Id).ToArray());
            Frames(run, time = time.AddMinutes(1));
            Frames(run, time += LogNodeRest.Rest);
        }

        Assert.Equal(5, worker.Batches.Count);
        Assert.Equal(Ids(tools[^1]), worker.Batches[^1].Ids);
        Assert.DoesNotContain(run.TakeNotes(), n => n.Contains("left out"));
    }

    [Fact]
    public void Tries_that_bring_some_of_the_item_dont_count_towards_giving_up()
    {
        // The file takes five ore and each visit gives one.
        var worker = new Worker { Facts = { [File.Id] = Needs([Hardsilver]) } };
        var run = Make(worker, File);
        var time = Now;
        Frames(run, time);
        for (var held = 1; held <= 4; held++)
        {
            worker.Bags[Hardsilver] = held;
            NodeUsedUp(worker, File);
            Frames(run, time = time.AddMinutes(1));
            Frames(run, time += LogNodeRest.Rest);
        }

        Assert.Equal(5, worker.Batches.Count);
        Assert.DoesNotContain(run.TakeNotes(), n => n.Contains("left out"));
    }

    [Fact]
    public void A_first_visit_that_brings_some_is_not_an_empty_one()
    {
        var worker = new Worker { Facts = { [File.Id] = Needs([Hardsilver]) } };
        var run = Make(worker, File);
        var time = Now;
        Frames(run, time);
        for (var round = 1; round <= LogNodeRest.EmptyRounds; round++)
        {
            worker.Bags[Hardsilver] = 1; // the first visit's; the next two bring nothing
            NodeUsedUp(worker, File);
            Frames(run, time = time.AddMinutes(1));
            Frames(run, time += LogNodeRest.Rest);
        }

        Assert.Equal(4, worker.Batches.Count);
    }

    [Fact]
    public void An_entry_planned_again_without_being_done_is_no_progress()
    {
        // The saw's share of the ore was in the bags, but it wasn't crafted either: the third empty try gives the file up.
        var worker = new Worker { Facts = { [File.Id] = Needs([Hardsilver]), [Saw.Id] = Needs([Hardsilver]) } };
        var run = Make(worker, File, Saw);
        var time = Now;
        Frames(run, time);
        for (var round = 1; round <= LogNodeRest.EmptyRounds; round++)
        {
            Assert.Equal(round, worker.Batches.Count);
            NodeUsedUp(worker, File);
            Frames(run, time = time.AddMinutes(1));
            Frames(run, time += LogNodeRest.Rest);
        }

        Assert.Contains(run.TakeNotes(), n => n == "Iron File left out: Can't gather Hardsilver Ore: no node you can reach.");
    }

    [Fact]
    public void A_batch_that_failed_at_once_doesnt_send_the_run_straight_back_to_the_node()
    {
        var worker = new Worker { Facts = { [File.Id] = Needs([Hardsilver]), [Pick.Id] = Needs([Other]) } };
        var run = Make(worker, File, Pick);
        Frames(run, Now);
        NodeUsedUp(worker, File);
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Ids(Pick), worker.Batches[1].Ids);
        worker.Failure = "No gil for the teleport.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1).AddSeconds(5));

        Assert.Equal(2, worker.Batches.Count); // a few seconds bring no node back

        Frames(run, Now.AddMinutes(1) + LogNodeRest.Rest);

        Assert.Equal(Ids(File), worker.Batches[2].Ids);
    }

    [Fact]
    public void An_item_that_cant_be_had_at_all_still_leaves_its_entry_out_at_once()
    {
        var worker = new Worker { Facts = { [File.Id] = Needs([Hardsilver]), [Saw.Id] = Needs([Hardsilver, Other]) } };
        var run = Make(worker, File, Saw);
        Frames(run, Now);
        NodeUsedUp(worker, File, Saw);
        worker.FailedItems = [Hardsilver, Other]; // no node of Other at all
        Frames(run, Now.AddMinutes(1));

        Assert.Equal(new[] { "Iron Saw left out: Can't gather Hardsilver Ore: no node you can reach." }, run.TakeNotes().Where(n => n.Contains("left out")));
        Frames(run, Now.AddMinutes(1) + LogNodeRest.Rest);
        Assert.Equal(Ids(File), worker.Batches[1].Ids);
    }

    [Fact]
    public void Entries_tried_alone_dont_go_back_to_a_used_up_node_one_after_the_other()
    {
        var worker = new Worker { Facts = { [File.Id] = Needs([Hardsilver]), [Saw.Id] = Needs([Hardsilver]), [Pick.Id] = Needs([Other]) } };
        var run = Make(worker, File, Saw, Pick);
        Frames(run, Now);
        worker.Failure = "Could not finish the batch.";
        worker.Finished = true;
        Frames(run, Now.AddMinutes(1));
        Assert.Equal(Ids(File), worker.Batches[1].Ids);
        NodeUsedUp(worker, File);
        Frames(run, Now.AddMinutes(2));

        Assert.Equal(Ids(Pick), worker.Batches[2].Ids);
        worker.Credit[Pick.Id] = true;
        worker.Finished = true;
        Frames(run, Now.AddMinutes(3));

        Assert.Equal(Ids(File, Saw), worker.Batches[3].Ids);
        Assert.DoesNotContain(run.TakeNotes(), n => n.Contains("left out"));
    }

    [Fact]
    public void A_resume_forgets_the_rest()
    {
        var worker = new Worker { Facts = { [File.Id] = Needs([Hardsilver]) } };
        var run = Make(worker, File);
        Frames(run, Now);
        NodeUsedUp(worker, File);
        Frames(run, Now.AddMinutes(1));
        run.Pause(Now.AddMinutes(1));
        Assert.True(run.Paused);

        run.Resume(Now.AddMinutes(1));
        Frames(run, Now.AddMinutes(1));

        Assert.Equal(2, worker.Batches.Count);
    }
}
