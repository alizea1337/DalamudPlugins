using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LogBatchTests
{
    private const uint Ore = 1, Log = 2, TimedLog = 3, Sand = 4, Silk = 5;
    private static readonly LogBatchLimits Roomy = new(FreeSlots: 100, Reserve: 5, GilLeft: null);

    private static LogBatchCandidate Entry(uint id, uint[]? obtain = null, uint[]? timed = null, int newStacks = 0, long gil = 0,
        uint? item = null, string? blocked = null)
    {
        var entry = new LogEntry(id, item ?? 1000 + id, 8, 10, $"Entry {id}");
        var stacks = Enumerable.Range(0, newStacks).Select(n => (uint)(id * 100 + n)).ToHashSet();
        var allObtain = (obtain ?? []).Concat(timed ?? []).ToHashSet();
        return new LogBatchCandidate(entry, new LogBatchFacts(blocked, allObtain, (timed ?? []).ToHashSet(), BagStacks.AllAtOnce(stacks), gil));
    }

    private static LogBatchCandidate At(LogBatchCandidate c, params (uint Item, uint Point)[] nodes)
        => c with { Facts = c.Facts with { Nodes = nodes } };

    [Fact]
    public void When_only_two_fit_take_different_items_on_one_node_before_another_node_in_the_same_zone()
    {
        var ranked = new[]
        {
            At(Entry(1, [Ore], newStacks: 1), (Ore, 40)),
            At(Entry(2, [Log], newStacks: 1), (Log, 41)),
            At(Entry(3, [Sand], newStacks: 1), (Sand, 42), (Sand, 40)),
        };
        var choice = LogBatch.Choose(ranked, new LogBatchLimits(8, 5, null), zones: _ => [130]);
        Assert.Equal(new uint[] { 1, 3 }, Ids(choice));
    }

    [Theory]
    [InlineData(8, true)]
    [InlineData(7, false)]
    public void A_batch_for_the_rest_alone_has_to_fit_the_bags_too(int freeSlots, bool goes)
    {
        var held = Entry(1, [Ore], timed: [TimedLog], newStacks: 2);
        var timed = new HashSet<uint> { TimedLog };
        var choice = LogBatch.Choose([held], Roomy, parkedItems: timed, restFor: timed, restLimits: new LogBatchLimits(freeSlots, 5, null));
        Assert.True(choice.RestOnly);
        Assert.Equal(goes ? new uint[] { 1 } : [], Ids(choice));
    }

    [Fact]
    public void A_due_window_includes_other_items_on_its_node_only()
    {
        var due = At(Entry(1, [Ore], timed: [TimedLog]), (Ore, 40), (TimedLog, 50));
        var unrelated = At(Entry(2, [Sand]), (Sand, 40));
        var alsoDue = At(Entry(3, timed: [Silk]), (Silk, 50));
        var choice = LogBatch.Choose([due, unrelated, alsoDue], Roomy,
            due: new HashSet<LogEntry> { due.Entry }, dueItems: new HashSet<uint> { TimedLog });
        Assert.Equal(new uint[] { 1, 3 }, Ids(choice));
    }

    /// <summary>What the run would still have to fetch elsewhere can make it miss the window it goes back for.</summary>
    [Fact]
    public void A_due_window_leaves_out_entries_that_need_something_from_elsewhere()
    {
        var due = At(Entry(1, [Ore], timed: [TimedLog]), (Ore, 40), (TimedLog, 50));
        var sameNeeds = At(Entry(2, [Ore], timed: [TimedLog]), (Ore, 40), (TimedLog, 50));
        var sameNode = At(Entry(3, [Log], timed: [TimedLog]), (Log, 50), (TimedLog, 50));
        var alsoElsewhere = At(Entry(4, [Sand], timed: [TimedLog]), (Sand, 41), (TimedLog, 50));
        var choice = LogBatch.Choose([due, sameNeeds, sameNode, alsoElsewhere], Roomy,
            due: new HashSet<LogEntry> { due.Entry }, dueItems: new HashSet<uint> { TimedLog });
        Assert.Equal(new uint[] { 1, 2, 3 }, Ids(choice));
    }

    [Fact]
    public void A_due_window_leaves_out_entries_whose_materials_are_still_with_a_retainer()
    {
        static LogBatchCandidate AtRetainer(LogBatchCandidate c) => c with { Facts = c.Facts with { FromRetainers = true } };
        var due = Entry(1, timed: [TimedLog]);
        var ready = AtRetainer(Entry(2));
        var sameNode = AtRetainer(Entry(3, timed: [TimedLog]));
        LogBatchChoice Choose(LogBatchCandidate first) => LogBatch.Choose([first, ready, sameNode, Entry(4)], Roomy,
            due: new HashSet<LogEntry> { due.Entry }, dueItems: new HashSet<uint> { TimedLog });

        Assert.Equal(new uint[] { 1, 4 }, Ids(Choose(due)));
        // The group visits the bell itself: the others come along.
        Assert.Equal(new uint[] { 1, 3, 2, 4 }, Ids(Choose(AtRetainer(due))));
    }

    [Fact]
    public void Entries_that_need_a_parked_node_get_the_rest_only_when_nothing_else_can_go()
    {
        var both = Entry(1, [Sand], timed: [TimedLog]);
        var onlyTheNode = Entry(2, timed: [TimedLog]);
        var usedUp = Entry(3, [Ore, Sand], timed: [TimedLog]);
        var parked = new HashSet<uint> { TimedLog, Ore };
        var forRest = new HashSet<uint> { TimedLog };

        var choice = LogBatch.Choose([both, onlyTheNode, usedUp], Roomy, parkedItems: parked, restFor: forRest);
        Assert.Equal(new uint[] { 1 }, Ids(choice));
        Assert.True(choice.RestOnly);
        choice = LogBatch.Choose([both, onlyTheNode, usedUp, Entry(4, [Log])], Roomy, parkedItems: parked, restFor: forRest);
        Assert.Equal(new uint[] { 4 }, Ids(choice));
        Assert.False(choice.RestOnly);
        Assert.Empty(LogBatch.Choose([both, onlyTheNode, usedUp], Roomy, parkedItems: parked).Entries);
    }

    [Fact]
    public void Entries_that_need_scrips_go_after_the_others_in_a_batch_of_their_own()
    {
        LogBatchCandidate Scrips(uint id) => Entry(id, [Ore]) with { Facts = Entry(id, [Ore]).Facts with { Scrips = true } };
        Assert.Equal(new uint[] { 2, 4 }, Ids(LogBatch.Choose([Scrips(1), Entry(2, [Ore]), Scrips(3), Entry(4)], Roomy)));
        Assert.Equal(new uint[] { 1, 3 }, Ids(LogBatch.Choose([Scrips(1), Scrips(3)], Roomy)));
        // Heading back for a timed node, one that needs scrips would hold up the rest as well.
        var due = Entry(5, timed: [TimedLog]);
        Assert.Equal(new uint[] { 5, 4 }, Ids(LogBatch.Choose([due, Scrips(1), Entry(4)], Roomy,
            due: new HashSet<LogEntry> { due.Entry }, dueItems: new HashSet<uint> { TimedLog, Ore })));
    }

    private static uint[] Ids(LogBatchChoice choice) => choice.Entries.Select(e => e.Id).ToArray();

    [Fact]
    public void Entries_that_share_a_material_are_planned_together_before_unrelated_ones()
    {
        var ranked = new[] { Entry(1, [Ore], newStacks: 1), Entry(2, [Log], newStacks: 1), Entry(3, [Ore, Sand], newStacks: 1) };

        var choice = LogBatch.Choose(ranked, new LogBatchLimits(FreeSlots: 8, Reserve: 5, GilLeft: null));

        Assert.Equal(new uint[] { 1, 3 }, Ids(choice));
    }

    [Fact]
    public void Entries_that_need_the_same_timed_node_go_in_one_batch()
    {
        var ranked = new[]
        {
            Entry(1, timed: [TimedLog], newStacks: 1),
            Entry(2, [Ore, Log, Sand], newStacks: 1),
            Entry(3, [Ore, Log, Sand], newStacks: 1),
            Entry(4, timed: [TimedLog], newStacks: 1),
        };

        var choice = LogBatch.Choose(ranked, new LogBatchLimits(FreeSlots: 8, Reserve: 5, GilLeft: null));

        Assert.Equal(new uint[] { 1, 4 }, Ids(choice));
    }

    [Fact]
    public void A_batch_never_holds_more_than_ten_entries()
    {
        var ranked = Enumerable.Range(1, 12).Select(i => Entry((uint)i, [Ore])).ToList();

        var choice = LogBatch.Choose(ranked, Roomy);

        Assert.Equal(10, choice.Entries.Count);
        Assert.Equal(LogBatch.MaxEntries, choice.Entries.Count);
    }

    [Fact]
    public void A_batch_stops_growing_before_the_bags_reach_the_free_slot_reserve()
    {
        // 12 free slots, 5 kept free and one to spare: 6 new stacks fit, two entries of three each.
        var ranked = Enumerable.Range(1, 4).Select(i => Entry((uint)i, [Ore], newStacks: 3)).ToList();

        var choice = LogBatch.Choose(ranked, new LogBatchLimits(FreeSlots: 12, Reserve: 5, GilLeft: null));

        Assert.Equal(new uint[] { 1, 2 }, Ids(choice));
    }

    [Fact]
    public void A_batch_grows_by_what_is_in_the_bags_at_one_moment_not_by_all_that_passes_through_them()
    {
        // Three bought materials, the same for each entry, are used up again; each piece stays.
        IReadOnlySet<uint> bought = new HashSet<uint> { 11, 12, 13 };
        LogBatchCandidate Piece(uint id) => Entry(id) is var c
            ? c with { Facts = c.Facts with { Stacks = new BagStacks(bought, new HashSet<uint> { id * 100 }, new HashSet<uint>(), 1) } } : c;
        var ranked = Enumerable.Range(1, 6).Select(i => Piece((uint)i)).ToList();

        // Four fit at once: three materials with one piece beside them, or four pieces at the end.
        var choice = LogBatch.Choose(ranked, new LogBatchLimits(FreeSlots: 10, Reserve: 5, GilLeft: null));

        Assert.Equal(new uint[] { 1, 2, 3, 4 }, Ids(choice));
    }

    /// <summary>
    /// With one entry whose stacks all count at once (a retainer's materials, a timed node) the plan for the whole batch counts all at once
    /// too. The choice counts the same way, or it takes entries that then have to be left out again, the small ones that fit first.
    /// </summary>
    [Fact]
    public void Beside_an_entry_counted_all_at_once_the_others_are_counted_so_too()
    {
        LogBatchCandidate With(uint id, BagStacks stacks) => Entry(id) is var c ? c with { Facts = c.Facts with { Stacks = stacks } } : c;
        // A bought material, then what is made of it one after the other: two at a time.
        BagStacks InOrder(params uint[] items) => new(new HashSet<uint> { items[0] }, new HashSet<uint> { items[^1] }, new HashSet<uint>(), 1) { All = items.ToHashSet() };
        var ranked = new[]
        {
            With(1, BagStacks.AllAtOnce(new HashSet<uint> { 11, 12 })),
            With(2, InOrder(21, 22, 23)),
            With(3, InOrder(31, 32)),
        };

        // Four fit: the first and the third. The second would be a fifth.
        var choice = LogBatch.Choose(ranked, new LogBatchLimits(FreeSlots: 10, Reserve: 5, GilLeft: null));

        Assert.Equal(new uint[] { 1, 3 }, Ids(choice));
    }

    [Fact]
    public void Beside_an_entry_counted_all_at_once_a_shared_item_counts_once()
    {
        var first = BagStacks.AllAtOnce(new HashSet<uint> { 11, 12, 13 });
        var second = new BagStacks(new HashSet<uint> { 11 }, new HashSet<uint> { 23 }, new HashSet<uint>(), 2) { All = new HashSet<uint> { 11, 12, 23 } };

        Assert.Equal(4, BagStacks.Together([first, second]));
    }

    [Fact]
    public void One_entry_alone_always_goes_even_when_the_bags_are_tight()
    {
        var ranked = new[] { Entry(1, [Ore], newStacks: 3), Entry(2, [Ore], newStacks: 1) };

        var choice = LogBatch.Choose(ranked, new LogBatchLimits(FreeSlots: 6, Reserve: 5, GilLeft: null));

        Assert.Equal(new uint[] { 1 }, Ids(choice));
    }

    [Fact]
    public void A_batch_stays_within_the_gil_the_run_may_still_spend()
    {
        var ranked = new[] { Entry(1, [Ore], gil: 4000), Entry(2, [Ore], gil: 7000), Entry(3, [Ore], gil: 5000) };

        var choice = LogBatch.Choose(ranked, new LogBatchLimits(FreeSlots: 100, Reserve: 5, GilLeft: 10_000));

        Assert.Equal(new uint[] { 1, 3 }, Ids(choice));
    }

    [Fact]
    public void Two_entries_that_make_the_same_item_never_share_a_batch()
    {
        var ranked = new[] { Entry(1, [Ore], item: 777), Entry(2, [Ore], item: 777), Entry(3, [Ore]) };

        var choice = LogBatch.Choose(ranked, Roomy);

        Assert.Equal(new uint[] { 1, 3 }, Ids(choice));
    }

    [Fact]
    public void Blocked_entries_stay_out_with_their_reason()
    {
        var ranked = new[] { Entry(1, blocked: "Needs ARM level 40."), Entry(2, [Ore]) };

        var choice = LogBatch.Choose(ranked, Roomy);

        Assert.Equal(new uint[] { 2 }, Ids(choice));
        var (entry, reason) = Assert.Single(choice.Blocked);
        Assert.Equal(1u, entry.Id);
        Assert.Equal("Needs ARM level 40.", reason);
    }

    [Fact]
    public void Entries_ready_to_craft_join_a_due_window_batch()
    {
        var parked = Entry(1, timed: [TimedLog]);
        var ready = Entry(2);
        var sameNode = Entry(3, timed: [TimedLog]);
        var unrelated = Entry(4, [Ore]);

        var choice = LogBatch.Choose(new[] { unrelated, ready, parked, sameNode }, Roomy,
            due: new HashSet<LogEntry> { parked.Entry }, dueItems: new HashSet<uint> { TimedLog });

        Assert.Equal(new uint[] { 1, 3, 2 }, Ids(choice));
    }

    [Fact]
    public void Entries_needing_a_parked_node_wait_for_its_group()
    {
        var ranked = new[] { Entry(1, timed: [TimedLog]), Entry(2, [Ore, TimedLog]), Entry(3, [Ore]) };

        var choice = LogBatch.Choose(ranked, Roomy, parkedItems: new HashSet<uint> { TimedLog });

        Assert.Equal(new uint[] { 3 }, Ids(choice));
    }

    [Fact]
    public void A_due_entry_is_never_held_back_for_another_groups_node()
    {
        var due = Entry(1, [Silk], timed: [TimedLog]);

        var choice = LogBatch.Choose(new[] { due, Entry(2, [Ore]) }, Roomy,
            due: new HashSet<LogEntry> { due.Entry }, dueItems: new HashSet<uint> { TimedLog }, parkedItems: new HashSet<uint> { Silk });

        Assert.Equal(new uint[] { 1 }, Ids(choice));
    }

    [Fact]
    public void Entries_in_the_same_zones_come_before_others_that_share_as_much()
    {
        var ranked = new[] { Entry(1, [Ore]), Entry(2, [Log]), Entry(3, [Sand]) };
        var zones = new Dictionary<uint, uint[]> { [1] = [130], [2] = [140], [3] = [130] };

        var choice = LogBatch.Choose(ranked, new LogBatchLimits(FreeSlots: 100, Reserve: 5, GilLeft: null), zones: e => zones[e.Id]);

        Assert.Equal(new uint[] { 1, 3, 2 }, Ids(choice));
    }
}
