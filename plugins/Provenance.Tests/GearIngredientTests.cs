using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public class GearIngredientTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;
    private static readonly GearSlot Mail = new(1238, 0, 3021, 42);
    private static readonly GearFrame Start = new(Mail, Unselected: true, SelectionFits: true, Plain: true, PickerOpen: false, Busy: false);

    [Fact]
    public void Vintage_scale_mail_needs_a_specific_piece_even_when_the_quantity_is_full()
    {
        Assert.Equal(IngredientPick.Ready, CraftStartCheck.Pick(1, (1, 0), (1, 0), false));
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Wait, choice.Next(Start, Now));
        var picker = Start with { PickerOpen = true };
        Assert.Equal(GearAction.Select, choice.Next(picker, Now));
        Assert.Equal(GearAction.Wait, choice.Next(picker, Now));
        Assert.Equal(GearAction.Wait, choice.Next(Start, Now));
        Assert.Equal(GearAction.Ready, choice.Next(Start with { Unselected = false }, Now));
    }

    [Fact]
    public void Neither_click_can_happen_in_a_scene_and_waiting_cannot_extend_the_deadline()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Wait, choice.Next(Start with { Busy = true }, Now));
        Assert.Equal(GearAction.Open, choice.Next(Start, Now.AddSeconds(1)));
        var busy = Start with { PickerOpen = true, Busy = true };
        Assert.Equal(GearAction.Wait, choice.Next(busy, Now.AddSeconds(2)));
        Assert.Equal(GearAction.Stop, choice.Next(busy, Now.AddSeconds(30)));
    }

    [Fact]
    public void A_late_picker_cannot_land_over_synthesis_even_if_the_row_temporarily_looks_ready()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Wait, choice.Next(Start with { Unselected = false }, Now));
        Assert.Equal(GearAction.Select, choice.Next(Start with { PickerOpen = true }, Now));
        Assert.Equal(GearAction.Stop, choice.Next(Start, Now.AddSeconds(15)));
    }

    [Fact]
    public void Cancelling_a_manual_choice_cannot_approve_a_later_automatic_selection()
    {
        var choice = new GearIngredient();
        var manual = Start with { Plain = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerOpen = true }, Now));
        Assert.Equal(GearAction.Manual, choice.Next(manual, Now));
        Assert.Equal(GearAction.Manual, choice.Next(manual with { Unselected = false }, Now));
    }

    [Fact]
    public void Never_answer_a_pre_existing_picker_or_one_after_the_recipe_or_window_changed()
    {
        var picker = Start with { PickerOpen = true };
        Assert.Equal(GearAction.Manual, new GearIngredient().Next(picker, Now));
        foreach (var other in new[] { Mail with { Recipe = 1239 }, Mail with { Index = 1 },
                     Mail with { Item = 5072 }, Mail with { Notebook = 43 } })
        {
            var choice = new GearIngredient();
            Assert.Equal(GearAction.Open, choice.Next(Start, Now));
            Assert.Equal(GearAction.Stop, choice.Next(picker with { Slot = other }, Now));
        }
    }

    [Fact]
    public void A_protected_copy_needs_a_visible_manual_choice_then_a_valid_selection()
    {
        var choice = new GearIngredient();
        var manual = Start with { Plain = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual, Now));
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerOpen = true }, Now));
        Assert.Equal(GearAction.Manual, choice.Next(manual, Now)); // cancelled
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerOpen = true }, Now));
        Assert.Equal(GearAction.Ready, choice.Next(manual with { Unselected = false }, Now));
        Assert.Equal(GearAction.Stop, choice.Next(manual with { Unselected = false, SelectionFits = false }, Now));
    }

    [Fact]
    public void An_unsafe_copy_appearing_after_open_cannot_be_chosen_even_if_it_disappears_again()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        var picker = Start with { PickerOpen = true };
        Assert.Equal(GearAction.Manual, choice.Next(picker with { Plain = false }, Now));
        Assert.Equal(GearAction.Manual, choice.Next(picker, Now));
        Assert.Equal(GearAction.Stop, choice.Next(picker, Now.AddSeconds(61)));
    }

    [Fact]
    public void A_closed_picker_is_not_proof_and_a_confirmed_piece_is_rechecked_before_start()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(Start with { PickerOpen = true }, Now));
        var selected = Start with { Unselected = false };
        Assert.Equal(GearAction.Wait, choice.Next(selected with { SelectionFits = false }, Now));
        Assert.Equal(GearAction.Ready, choice.Next(selected, Now));
        Assert.Equal(GearAction.Stop, choice.Next(selected with { Plain = false }, Now));
        Assert.Equal(GearAction.Open, new GearIngredient().Next(Start, Now));
    }

    [Fact]
    public void Only_ordinary_pristine_unsaved_NQ_equipment_is_eligible_for_automatic_use()
    {
        var plain = new GearPiece(Ordinary: true, NormalQuality: true, Condition: 30000, Spiritbond: 0,
            Melded: false, Dyed: false, Glamoured: false, InGearset: false);
        Assert.True(plain.Safe);
        foreach (var piece in new[] { plain with { Ordinary = false }, plain with { NormalQuality = false },
                     plain with { Condition = 29999 }, plain with { Condition = 60000 }, plain with { Spiritbond = 1 },
                     plain with { Melded = true }, plain with { Dyed = true }, plain with { Glamoured = true },
                     plain with { InGearset = true } })
            Assert.False(piece.Safe);
    }

    [Fact]
    public void A_protected_preselection_or_an_unobserved_change_does_not_consent_to_consuming_it()
    {
        var choice = new GearIngredient();
        var selected = Start with { Unselected = false, Plain = false };
        Assert.Equal(GearAction.Manual, choice.Next(selected, Now));
        Assert.Equal(GearAction.Manual, choice.Next(selected with { PickerOpen = true }, Now));
        Assert.Equal(GearAction.Manual, choice.Next(selected, Now));
        Assert.Equal(GearAction.Stop, choice.Next(selected, Now.AddSeconds(60)));
    }
}
