using System.Collections.Generic;
using Provenance.Modules.Levequests.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LeveHandOverTests
{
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
    public void A_slot_the_game_filled_by_itself_is_picked_again_unless_it_links_to_the_chosen_stack()
    {
        // Slot 0 was pre-filled with a copy the run didn't choose: it is opened and the chosen stack picked over it.
        Assert.Equal(0, HandOverFill.NextSlot([new(Staged: true, PickedByRun: false, LinkedToPick: false), new(false, false, false)]));
        // A pre-filled slot that links to the chosen stack is that stack: nothing to change there.
        Assert.Equal(1, HandOverFill.NextSlot([new(Staged: true, PickedByRun: false, LinkedToPick: true), new(false, false, false)]));
        Assert.Equal(-1, HandOverFill.NextSlot([new(Staged: true, PickedByRun: true, LinkedToPick: false)]));
    }
}
