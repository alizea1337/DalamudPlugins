using System.Collections.Generic;
using Provenance.Core.Logic.Inventory;
using Provenance.Modules.Levequests.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LeveHandOverTests
{
    [Fact]
    public void A_late_request_cannot_replace_the_pending_receipt_or_reopen_the_last_set()
    {
        var state = new LeveRunState { Leve = 1647, Accepted = true, ChosenSets = 1 };
        state.BeginHandIn(new Dictionary<uint, int> { [36060] = 9 });
        state.BeginHandIn(new Dictionary<uint, int> { [36060] = 6 });
        Assert.Equal(9, state.BagsBefore[36060]);

        state.ConfirmSet();
        state.BeginHandIn(new Dictionary<uint, int> { [36060] = 6 });
        Assert.Equal(LevePending.None, state.Pending);
        Assert.Empty(state.BagsBefore);
        Assert.Equal(1, state.ConfirmedSets);
    }

    [Fact]
    public void The_next_set_waits_for_the_continuation_answer_to_settle()
    {
        var state = new LeveRunState { Accepted = true, ChosenSets = 3, ConfirmedSets = 1 };
        state.BeginContinue();
        state.BeginHandIn(new Dictionary<uint, int> { [4000] = 6 });
        Assert.Equal(LevePending.Continue, state.Pending);
        state.Clear();
        state.BeginHandIn(new Dictionary<uint, int> { [4000] = 6 });
        Assert.Equal(LevePending.HandIn, state.Pending);
    }

    private static PickerEntry Entry(uint item, bool hq, int bag, int slot, bool symbolic = false, bool mainBag = true, bool locked = false)
        => new(item, hq, symbolic, mainBag, locked, bag, slot);

    [Fact]
    public void A_crafted_copy_stays_safe_when_the_only_ineligible_entry_of_the_item_is_the_other_quality()
    {
        // The run crafted a normal Bronze Saw into bag 1 slot 3; the player's own high-quality saw sits in the armoury
        // chest. The picker lists both: a staged copy can only stand for the normal one, so it may be trusted.
        var pick = new StagedPick(5000, 1, false, Bag: 1, BagSlot: 3);
        var entries = new List<PickerEntry?> { Entry(5000, true, 3500, 0, mainBag: false), Entry(5000, false, 1, 3) };

        var choice = PickerScan.Find(entries, pick);

        Assert.Equal(1, choice.At);
        Assert.True(choice.SafeCopies);
    }

    [Fact]
    public void An_ineligible_entry_of_the_same_item_and_quality_still_makes_a_copy_ambiguous()
    {
        var pick = new StagedPick(5000, 1, false, Bag: 1, BagSlot: 3);
        var entries = new List<PickerEntry?> { Entry(5000, false, 3500, 0, mainBag: false), Entry(5000, false, 1, 3), Entry(5000, false, 2, 0, locked: true) };

        var choice = PickerScan.Find(entries, pick);

        Assert.Equal(1, choice.At);
        Assert.False(choice.SafeCopies);
        Assert.Equal(1, choice.Tally.OutsideBags);
        Assert.Equal(1, choice.Tally.Protected);
    }

    [Fact]
    public void An_unreadable_entry_makes_a_copy_ambiguous_and_a_missing_stack_is_not_picked()
    {
        var pick = new StagedPick(5000, 1, true, Bag: 1, BagSlot: 3);

        Assert.False(PickerScan.Find(new List<PickerEntry?> { null, Entry(5000, true, 1, 3) }, pick).SafeCopies);
        // The right slot in the wrong quality, or as a symbolic entry, isn't the picked stack.
        Assert.Equal(-1, PickerScan.Find(new List<PickerEntry?> { Entry(5000, false, 1, 3), Entry(5000, true, 1, 3, symbolic: true) }, pick).At);
    }

    [Fact]
    public void The_stack_which_was_chosen_must_still_be_an_eligible_main_bag_entry_when_the_picker_opens()
    {
        var pick = new StagedPick(36060, 3, false, Bag: 0, BagSlot: 0);

        Assert.Equal(-1, PickerScan.Find([Entry(36060, false, 0, 0, locked: true)], pick).At);
        Assert.Equal(-1, PickerScan.Find([Entry(36060, false, 0, 0, mainBag: false)], pick).At);
        Assert.Equal(0, PickerScan.Find([Entry(36060, false, 0, 0)], pick).At);
    }

    [Fact]
    public void Incomplete_picker_and_a_list_from_a_different_window_never_receive_an_entry_press()
    {
        var pick = new StagedPick(36060, 3, false, 0, 0);
        Assert.Equal(-1, PickerScan.Find([Entry(36060, false, 0, 0), null], pick).At);
        var window = new HandOverWindow(47);
        Assert.False(window.MayUseMenu(49, 50, 0));
        Assert.False(window.MayUseMenu(0, 0, 52));
        Assert.True(window.MayUseMenu(47, 0, 0));
        Assert.True(window.MayUseMenu(0, 47, 0));
        Assert.True(window.MayUseMenu(0, 0, 47));
        // Some lists omit their parent. The open action and trade agent must still match.
        Assert.True(window.MayUseMenu(0, 0, 0));
    }

    [Fact]
    public void An_unlinked_copy_loses_its_proof_if_a_protected_stack_of_the_same_quality_appears()
    {
        var pick = new StagedPick(36060, 3, false, 0, 0);
        var offered = new StagedItem(36060, 3, false, false, 0, 0);
        var ordinary = new BagStack(0, 36060, false, 3, false);
        var locked = new BagStack(1, 36060, false, 3, true);
        Assert.True(StagedItem.Matches(offered, pick, true, [ordinary, locked with { HighQuality = true }]));
        Assert.False(StagedItem.Matches(offered, pick, true, [ordinary, locked]));
        Assert.True(StagedItem.Matches(offered with { Linked = true }, pick, false, [ordinary, locked]));
    }

    [Fact]
    public void The_mountain_steeped_waits_for_one_request_and_a_populated_picker_before_offering_three_cups()
    {
        var window = new HandOverWindow(47);
        Assert.False(HandOverWindow.RequestReady(1, 0, 5));
        Assert.False(HandOverWindow.RequestReady(0, 1, 5));
        Assert.True(HandOverWindow.RequestReady(1, 1, 5));
        var slots = new[] { new LeveSlot(36060, 3, false) };
        var picks = SlotPicks.ForSetWhole(slots, [new BagStack(0, 36060, false, 9, false)], new Dictionary<(uint, bool), int>());
        var pick = Assert.Single(picks!);
        Assert.Equal(3, pick.Count);
        Assert.Equal(FillAction.Open, window.Next(0, false, -1, 0, 140));
        window.Opened(0);
        Assert.Equal(FillAction.WaitForList, window.Next(0, true, -1, 0, 140));
        Assert.Equal(FillAction.WaitForList, window.Next(0, true, 0, 0, 140));
        Assert.Equal(FillAction.Pick, window.Next(0, true, 0, 1, 140));
        window.Picked();
        Assert.Equal(FillAction.WaitForClose, window.Next(-1, true, 0, 1, 140));
        Assert.Equal(FillAction.CheckOffer, window.Next(-1, false, -1, 0, 140));
        Assert.True(StagedItem.Matches(new(36060, 9, false, true, 0, 0), new(36060, 3, false, 0, 0), false));
        Assert.Equal(SetReceipt.HandedIn, SetReceipts.Check(new Dictionary<uint, int> { [36060] = 9 },
            new Dictionary<uint, int> { [36060] = 6 }, new Dictionary<uint, int> { [36060] = 3 }));
    }

    [Fact]
    public void A_picker_is_only_used_for_the_window_and_slot_we_opened_and_for_a_complete_option_list()
    {
        var window = new HandOverWindow(47);
        Assert.True(window.Owns(47));
        Assert.False(window.Owns(0));
        Assert.False(window.Owns(48));
        Assert.False(new HandOverWindow(0).Owns(0));
        Assert.False(HandOverWindow.RequestReady(6, 6, 5));
        Assert.False(HandOverWindow.RequestReady(2, 1, 5));
        Assert.Equal(FillAction.WaitForClose, window.Next(0, true, 0, 1, 140));
        window.Opened(0);
        foreach (var options in new[] { -1, 0, 141 })
            Assert.Equal(FillAction.WaitForList, window.Next(0, true, 0, options, 140));
        Assert.Equal(FillAction.WaitForList, window.Next(0, true, 1, 1, 140));
        Assert.Equal(FillAction.Pick, window.Next(0, true, 0, 140, 140));
        window.Picked();
        Assert.Equal(FillAction.WaitForClose, window.Next(0, true, 0, 1, 140));
        Assert.Equal(FillAction.WaitForClose, window.Next(1, true, 1, 1, 140));
    }

    [Fact]
    public void Recheck_reservations_for_the_entire_set_even_when_each_slot_has_its_own_stack()
    {
        var picks = new[] { new StagedPick(5000, 1, false, 1, 0), new StagedPick(5000, 1, false, 1, 1),
            new StagedPick(5000, 1, false, 1, 2) };
        var bags = new[] { new BagStack(1000, 5000, false, 1, false), new BagStack(1001, 5000, false, 1, false),
            new BagStack(1002, 5000, false, 1, false), new BagStack(1003, 5000, false, 1, true) };
        var reserved = new Dictionary<(uint, bool), int> { [(5000, true)] = 1 };
        Assert.True(SlotPicks.LeavesReserved(picks, bags, reserved));
        reserved[(5000, false)] = 1;
        Assert.False(SlotPicks.LeavesReserved(picks, bags, reserved));
        bags[3] = bags[3] with { Protected = false };
        Assert.True(SlotPicks.LeavesReserved(picks, bags, reserved));
    }

    [Fact]
    public void A_slot_the_game_filled_by_itself_is_picked_again_unless_it_links_to_the_chosen_stack()
    {
        // Slot 0 was pre-filled with a copy the run didn't choose: it is opened and the chosen stack picked over it.
        Assert.Equal(0, HandOverFill.NextSlot([new(Staged: true, PickedByRun: false, LinkedToPick: false), new(false, false, false)]));
        // A pre-filled slot that links to the chosen stack is that stack: nothing to change there.
        Assert.Equal(1, HandOverFill.NextSlot([new(Staged: true, PickedByRun: false, LinkedToPick: true), new(false, false, false)]));
        Assert.Equal(-1, HandOverFill.NextSlot([new(Staged: true, PickedByRun: true, LinkedToPick: false)]));
    }
}
