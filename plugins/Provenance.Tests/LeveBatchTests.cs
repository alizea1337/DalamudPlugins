using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Levequests.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LeveBatchTests
{
    private const uint Bsm = 10;
    private static readonly Dictionary<(uint, bool), int> NothingInBags = new();

    private static LeveInfo Leve(uint id, uint item, int count = 1, int sets = 1, int cost = 1, uint exp = 1000)
        => new(id, Bsm, 50, [new LeveSlot(item, count, false)], sets, cost, exp, 100);

    private static List<uint> Ids(IEnumerable<LeveInfo> leves) => leves.Select(l => l.Id).ToList();

    [Fact]
    public void Leves_of_the_same_counter_are_taken_along_in_order_while_the_allowances_last()
    {
        var first = Leve(1, 5001);
        var candidates = new[] { Leve(2, 5002), Leve(3, 5003, cost: 10), Leve(4, 5004), Leve(5, 5005) };

        var extras = LeveBatch.Extras(first, candidates, spendable: 2, journalRoom: 15, expLeft: null, bagRoom: 50, NothingInBags, _ => true);

        // The large-scale one doesn't fit the budget; cheaper ones after it still do.
        Assert.Equal([2u, 4u], Ids(extras));
    }

    [Fact]
    public void The_journal_room_and_the_visit_limit_bound_the_batch()
    {
        var first = Leve(1, 5001);
        var candidates = Enumerable.Range(2, 20).Select(i => Leve((uint)i, (uint)(5000 + i))).ToList();

        Assert.Equal([2u, 3u], Ids(LeveBatch.Extras(first, candidates, 99, journalRoom: 2, null, 50, NothingInBags, _ => true)));
        Assert.Equal(LeveBatch.MaxPerVisit - 1, LeveBatch.Extras(first, candidates, 99, 15, null, 50, NothingInBags, _ => true).Count);
    }

    [Fact]
    public void Readiness_is_judged_on_the_whole_batch_so_shared_stock_is_never_counted_twice()
    {
        // Two leves each want three ingots; the bags (and what can be made) cover three in all.
        var first = Leve(1, 5001, count: 3);
        var candidates = new[] { Leve(2, 5001, count: 3), Leve(3, 5009) };
        bool Ready(IReadOnlyList<LeveInfo> batch) => LeveBatch.Combined(batch).Slots.Where(s => s.ItemId == 5001).Sum(s => s.Count) <= 3;

        Assert.Equal([3u], Ids(LeveBatch.Extras(first, candidates, 99, 15, null, 50, NothingInBags, Ready)));
    }

    [Fact]
    public void No_more_leves_are_taken_than_the_experience_left_to_the_target_needs()
    {
        var first = Leve(1, 5001, exp: 1000);
        var candidates = new[] { Leve(2, 5002, exp: 1000), Leve(3, 5003, exp: 1000), Leve(4, 5004, exp: 1000) };

        // Each leve may pay double (high quality): 5,000 left is reached by the run's own leve and two more at most.
        Assert.Equal([2u, 3u], Ids(LeveBatch.Extras(first, candidates, 99, 15, expLeft: 5000, 50, NothingInBags, _ => true)));
        Assert.Empty(LeveBatch.Extras(first, candidates, 99, 15, expLeft: 2000, 50, NothingInBags, _ => true));
    }

    [Fact]
    public void Copies_go_into_the_room_left_in_unprotected_stacks_first_then_need_free_slots()
    {
        var first = Leve(1, 5001);
        var candidates = new[] { Leve(2, 5002, count: 5), Leve(3, 5003, count: 5), Leve(4, 5004, count: 5) };
        // 5003 has room for 3 more in a stack already there; 5004 for 5; stacks hold 10.
        var room = new Dictionary<(uint, bool), int> { [(5003, false)] = 3, [(5004, false)] = 5 };

        // One free slot: leve 2 takes it; leve 3 fills its stack's room and still needs a slot (none left); leve 4 fits its stack.
        Assert.Equal([2u, 4u], Ids(LeveBatch.Extras(first, candidates, 99, 15, null, bagRoom: 1, room, _ => true, stackSize: _ => 10)));
    }

    [Fact]
    public void The_room_one_leve_takes_isnt_there_for_the_next_and_high_quality_needs_its_own_stack()
    {
        var first = Leve(1, 5001);
        var room = new Dictionary<(uint, bool), int> { [(5004, false)] = 5 };
        var twice = new[] { Leve(5, 5004, count: 5), Leve(6, 5004, count: 5) };

        // The first fills the stack's room; the second needs the one free slot; with no free slot it stays.
        Assert.Equal([5u, 6u], Ids(LeveBatch.Extras(first, twice, 99, 15, null, bagRoom: 1, room, _ => true, stackSize: _ => 10)));
        // High quality never goes into a normal stack's room: it needs a slot of its own.
        var hq = new LeveInfo(7, Bsm, 50, [new LeveSlot(5004, 5, true)], 1, 1, 1000, 100);
        Assert.DoesNotContain(LeveBatch.Extras(first, [Leve(8, 5009), hq], 99, 15, null, bagRoom: 1, room, _ => true, stackSize: _ => 10),
            l => l.Id == 7);
        // No free slot at all: nothing is taken along (what's made for it needs room too).
        Assert.Empty(LeveBatch.Extras(first, [Leve(4, 5004, count: 5)], 99, 15, null, bagRoom: 0, room, _ => true, stackSize: _ => 10));
    }

    [Fact]
    public void Items_that_dont_stack_need_a_slot_for_every_copy()
    {
        var first = Leve(1, 5001);
        // Three sets of one hammer each (hammers don't stack): three slots.
        var hammers = Leve(2, 5002, count: 1, sets: 3);

        Assert.Empty(LeveBatch.Extras(first, [hammers], 99, 15, null, bagRoom: 2, NothingInBags, _ => true, stackSize: _ => 1));
        Assert.Equal([2u], Ids(LeveBatch.Extras(first, [hammers], 99, 15, null, bagRoom: 3, NothingInBags, _ => true, stackSize: _ => 1)));
    }

    [Fact]
    public void The_experience_left_to_the_target_leaves_out_the_current_level_so_it_never_overshoots()
    {
        long ToNext(int level) => level * 100;

        // Level 50 to 53: the levels 51 and 52 in full (the progress into level 50 isn't read, so none of it counts).
        Assert.Equal(5100 + 5200, LeveBatch.ExpLeft(50, 53, ToNext));
        Assert.Equal(0, LeveBatch.ExpLeft(50, 51, ToNext));
        Assert.Null(LeveBatch.ExpLeft(50, 0, ToNext));
        Assert.Equal(0, LeveBatch.ExpLeft(53, 50, ToNext));
    }

    [Fact]
    public void The_combined_leve_holds_every_set_of_every_leve()
    {
        var combined = LeveBatch.Combined([Leve(1, 5001, count: 3, sets: 2), Leve(2, 5002)]);

        Assert.Equal(1, combined.Sets);
        Assert.Equal(7, combined.Slots.Sum(s => s.Count));
        Assert.Equal(3, combined.Slots.Count);
    }
}

public sealed class LeveBatchStateTests
{
    private static readonly Dictionary<uint, int> Set = new() { [5001] = 1 };
    private static Dictionary<uint, int> Bags(int n) => new() { [5001] = n };

    private static LeveRunState Accepted() => new() { Leve = 1, Job = 10, Cost = 1, Limit = 10, ChosenSets = 1, Accepted = true, Spent = 1, Band = 50 };

    [Fact]
    public void A_batch_acceptance_the_journal_shows_counts_its_own_cost_once_and_waits_its_turn()
    {
        var run = Accepted();
        run.BatchToAccept.AddRange([2u, 3u]);
        run.BeginBatchAccept(2, cost: 1, allowancesBefore: 50);

        var next = LeveReconcile.Run(run, journalReady: true, inJournal: true, Bags(1), Set, batchInJournal: true);
        LeveReconcile.Run(run, journalReady: true, inJournal: true, Bags(1), Set, batchInJournal: true);

        Assert.Equal(LeveStep.HandIn, next.Step);
        Assert.Equal(2, run.Spent);
        Assert.Equal([2u], run.BatchAccepted);
        // Away from the counter the rest of the batch isn't accepted any more.
        Assert.Empty(run.BatchToAccept);
        Assert.False(run.Adopted);
    }

    [Fact]
    public void A_batch_acceptance_the_journal_doesnt_show_counts_as_spent_and_lets_the_run_s_own_leve_go_on()
    {
        // It is never pressed again (the batch is dropped away from the counter); counting it keeps the run under its
        // limit should the acceptance land after all, and the run's own leve isn't held up by it.
        var run = Accepted();
        run.BeginBatchAccept(2, cost: 1, allowancesBefore: 50);

        var next = LeveReconcile.Run(run, journalReady: true, inJournal: true, Bags(1), Set, batchInJournal: false);

        Assert.Equal(LeveStep.HandIn, next.Step);
        Assert.Equal(2, run.Spent);
        // Kept as the run's own, should it land after all (its cost is counted): picked up as accepted only once the journal lists it.
        Assert.Equal([2u], run.BatchAccepted);
        Assert.Equal(LevePending.None, run.Pending);
    }

    [Fact]
    public void The_run_s_own_acceptance_never_takes_a_batch_leve_s_receipt()
    {
        var run = new LeveRunState { Leve = 1, Cost = 1, ChosenSets = 1 };
        run.BeginBatchAccept(2, cost: 10, allowancesBefore: 50);

        run.ConfirmAccept();

        Assert.Equal(0, run.Spent);
        Assert.False(run.Accepted);
    }

    [Fact]
    public void A_leve_the_run_accepted_in_a_batch_is_worked_as_its_own_with_every_set_not_adopted()
    {
        var run = Accepted();
        run.BeginBatchAccept(2, cost: 1, allowancesBefore: 50);
        run.ConfirmBatchAccept();

        run.NextLeve(new LeveInfo(2, 10, 50, [new LeveSlot(5002, 1, false)], 3, 1, 1000, 100), inJournal: true);
        var next = LeveReconcile.Run(run, journalReady: true, inJournal: true, new Dictionary<uint, int> { [5002] = 3 }, new Dictionary<uint, int> { [5002] = 1 });

        Assert.Equal(LeveStep.HandIn, next.Step);
        Assert.True(run.Accepted);
        Assert.False(run.Adopted);
        Assert.Equal(3, run.ChosenSets);
        Assert.Equal(2, run.Spent);
        Assert.Empty(run.BatchAccepted);
    }

    [Fact]
    public void A_batch_leve_that_left_the_journal_is_accepted_afresh_when_picked_again()
    {
        var run = Accepted();
        run.BeginBatchAccept(2, cost: 1, allowancesBefore: 50);
        run.ConfirmBatchAccept();

        run.NextLeve(new LeveInfo(2, 10, 50, [new LeveSlot(5002, 1, false)], 1, 1, 1000, 100), inJournal: false);

        Assert.False(run.Accepted);
        Assert.Empty(run.BatchAccepted);
        Assert.Equal(LeveStep.Accept, LeveReconcile.Run(run, journalReady: true, inJournal: false, new Dictionary<uint, int> { [5002] = 1 }, new Dictionary<uint, int> { [5002] = 1 }).Step);
    }
    [Fact]
    public void A_single_leve_takes_along_leves_of_its_own_band_and_a_band_run_of_its_band()
    {
        Assert.Equal(50, LeveBatch.BandFor(runBand: 0, leveLevel: 58));
        Assert.Equal(1, LeveBatch.BandFor(runBand: 0, leveLevel: 5));
        Assert.Equal(60, LeveBatch.BandFor(runBand: 60, leveLevel: 58));
    }

    [Fact]
    public void A_single_leve_goes_on_to_the_leves_it_took_along_in_their_order_skipping_those_not_in_the_journal_or_not_ready()
    {
        var accepted = new List<uint> { 2, 3, 4 };

        Assert.Equal((uint?)3, LeveBatch.NextAccepted(accepted, inJournal: id => id != 2, ready: _ => true));
        Assert.Equal((uint?)4, LeveBatch.NextAccepted(accepted, inJournal: _ => true, ready: id => id == 4));
        Assert.Null(LeveBatch.NextAccepted(accepted, inJournal: _ => false, ready: _ => true));
        Assert.Null(LeveBatch.NextAccepted([], inJournal: _ => true, ready: _ => true));
    }

    [Fact]
    public void A_single_leve_without_a_batch_ends_when_it_is_finished()
    {
        var run = new LeveRunState { Leve = 1, Job = 10, Cost = 1, Limit = 10, ChosenSets = 1, Accepted = true, Spent = 1 };

        Assert.False(run.GoesOn);
    }

    [Fact]
    public void A_single_leve_with_a_batch_goes_on_until_the_last_leve_it_took_along_is_finished()
    {
        var run = new LeveRunState { Leve = 1, Job = 10, Cost = 1, Limit = 10, ChosenSets = 1, Accepted = true, Spent = 1 };
        run.BeginBatchAccept(2, cost: 1, allowancesBefore: 50);
        run.ConfirmBatchAccept();

        Assert.True(run.GoesOn);
        run.FinishedLeves.Add(1);
        run.NextLeve(new LeveInfo(2, 10, 50, [new LeveSlot(5002, 1, false)], 1, 1, 1000, 100), inJournal: true);
        // The last one taken along: the run still goes to its end through the next-leve step (which then finds none).
        Assert.True(run.GoesOn);
        Assert.True(Accepted().GoesOn);
    }
}
