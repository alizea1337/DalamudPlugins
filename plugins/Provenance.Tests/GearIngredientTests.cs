using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public class GearIngredientTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;
    private static readonly GearSlot Mail = new(1238, 0, 3021, 42);
    private static readonly GearReading FilledMail = new(false, Nq: 1, Item: Mail.Item);
    private static readonly GearPiece MailPiece = new(true, true, 30000, 0, false, false, false, false);
    private static readonly GearFrame Start = new(Mail, [new GearCopy(0, 9, MailPiece, 0, 0, 0, default, default, default)])
    {
        Unselected = true, SelectionFits = true, NqAllowed = true, HighQuality = false,
        PickerId = 0, PickerReady = true, Busy = false, OtherStorageClear = true,
    };

    [Theory]
    [InlineData(false, 42)]
    [InlineData(true, 43)]
    public void A_confirmed_manual_piece_survives_preparation_of_the_same_craft(bool closedLog, int notebook)
    {
        var choice = new GearIngredient();
        var manual = Start with { NqAllowed = false };
        var selected = manual with { Unselected = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Ready, choice.Next(selected, Now));
        Assert.True(choice.PrepareAgain(closedLog));
        Assert.True(choice.PrepareAgain(false)); // food, then solve, then return to the recipe
        var reopened = selected with { Slot = Mail with { Notebook = (ushort)notebook } };
        Assert.Equal(GearAction.Ready, choice.Next(reopened, Now.AddMinutes(2)));
        Assert.Equal(GearAction.Stop, choice.Next(reopened with { HighQuality = true }, Now.AddMinutes(2)));
    }

    [Fact]
    public void Preparation_does_not_transfer_a_choice_to_a_new_recipe_or_different_stock()
    {
        var manual = Start with { NqAllowed = false };
        var chosen = manual with { Unselected = false };
        foreach (var other in new[] { chosen with { Slot = Mail with { Recipe = 1239 } },
                     chosen with { Copies = [chosen.Copies[0] with { Slot = 10 }] }, chosen with { HighQuality = true } })
        {
            var choice = new GearIngredient();
            Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
            Assert.False(choice.PrepareAgain(false));
            Assert.Equal(GearAction.Ready, choice.Next(chosen, Now));
            Assert.True(choice.PrepareAgain(true));
            Assert.Equal(GearAction.Stop, choice.Next(other, Now.AddMinutes(2)));
        }
    }

    [Fact]
    public void Reopening_a_cleared_row_or_indistinguishable_copies_requires_a_fresh_choice()
    {
        var single = Start with { NqAllowed = false };
        var multiple = single with { Copies = [single.Copies[0], single.Copies[0] with { Slot = 10 }] };
        foreach (var manual in new[] { single, multiple })
        {
            var choice = new GearIngredient();
            Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
            Assert.Equal(GearAction.Ready, choice.Next(manual with { Unselected = false }, Now));
            Assert.True(choice.PrepareAgain(true));
            var reopened = manual with { Unselected = manual.Copies.Length == 1, Slot = Mail with { Notebook = 43 } };
            Assert.Equal(GearAction.Manual, choice.Next(reopened, Now.AddSeconds(5)));
        }
    }

    [Fact]
    public void Reopening_a_recipe_inside_the_same_window_cannot_transfer_consent_to_a_duplicate()
    {
        var choice = new GearIngredient();
        var manual = Start with { NqAllowed = false, Copies = [Start.Copies[0], Start.Copies[0] with { Slot = 10 }] };
        var selected = manual with { Unselected = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Ready, choice.Next(selected, Now));
        Assert.True(choice.PrepareAgain(false));
        Assert.True(choice.PrepareAgain(true)); // Explicitly opening the original recipe can reuse the same notebook id.
        Assert.Equal(GearAction.Manual, choice.Next(selected, Now.AddSeconds(1)));
        Assert.Equal(GearNotice.ClearFirst, choice.Notice);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Losing_an_armoury_duplicate_during_preparation_requires_a_new_manual_choice(bool saved, bool countsReady)
    {
        var choice = new GearIngredient();
        var manual = Start with
        {
            Copies = [Start.Copies[0] with { Piece = MailPiece with { InGearset = saved } }],
            OtherStorageClear = false,
        };
        var selected = manual with { Unselected = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Ready, choice.Next(selected, Now));
        Assert.True(choice.PrepareAgain(true));
        var restored = selected with { OtherStorageClear = true };
        Assert.Equal(GearAction.Manual, choice.Next(restored with { SelectionFits = countsReady }, Now.AddSeconds(1)));
        Assert.Equal(GearAction.Manual, choice.Next(restored, Now.AddSeconds(2)));
        Assert.Equal(GearNotice.ClearFirst, choice.Notice);
        Assert.Equal(GearAction.Manual, choice.Next(restored with { PickerId = 52, Unselected = true }, Now.AddSeconds(3)));
        Assert.Equal(GearAction.Ready, choice.Next(restored, Now.AddSeconds(4)));
    }

    [Fact]
    public void A_row_filled_just_after_the_picker_closes_counts_as_the_choice()
    {
        var choice = new GearIngredient();
        var manual = Start with { NqAllowed = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Manual, choice.Next(manual, Now.AddSeconds(1)));
        Assert.Equal(GearAction.Ready, choice.Next(manual with { Unselected = false }, Now.AddSeconds(1.2)));
    }

    [Fact]
    public void A_row_still_empty_after_the_grace_is_a_cancellation_and_a_late_fill_never_counts()
    {
        var choice = new GearIngredient();
        var manual = Start with { NqAllowed = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Manual, choice.Next(manual, Now.AddSeconds(1)));
        Assert.Equal(GearAction.Stop, choice.Next(manual, Now.AddSeconds(3.1)));
        Assert.Equal(GearNotice.Cancelled, choice.Notice);
    }

    [Fact]
    public void A_chosen_piece_the_craft_cannot_use_says_so_instead_of_waiting_silently()
    {
        var choice = new GearIngredient();
        var manual = Start with { NqAllowed = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        var reserved = manual with { Unselected = false, HighQuality = true, SelectionFits = false };
        Assert.Equal(GearAction.Manual, choice.Next(reserved, Now.AddSeconds(1)));
        Assert.Equal(GearNotice.NotUsable, choice.Notice);
    }

    [Fact]
    public void The_log_may_lose_the_recipe_once_more_after_food_or_medicine()
    {
        var choice = new GearIngredient();
        var manual = Start with { NqAllowed = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Ready, choice.Next(manual with { Unselected = false }, Now));
        Assert.False(choice.TryReopen());
        Assert.True(choice.PrepareAgain(true));
        Assert.True(choice.TryReopen());
        Assert.True(choice.PrepareAgain(false));
        Assert.True(choice.PrepareAgain(true));
        Assert.False(choice.TryReopen());
    }

    [Fact]
    public void Losing_the_recipe_while_the_log_settles_allows_one_reopen_before_selection_only()
    {
        var choice = new GearIngredient();
        Assert.True(choice.TryReopen());
        Assert.True(choice.PrepareAgain(false));
        Assert.True(choice.PrepareAgain(true));
        Assert.False(choice.TryReopen());

        var started = new GearIngredient();
        Assert.Equal(GearAction.Open, started.Next(Start, Now));
        Assert.False(started.TryReopen());
    }

    [Fact]
    public void A_late_HQ_change_uses_one_retry_for_the_solve_instead_of_reselecting_first()
    {
        Assert.Equal(CraftStart.Solve, CraftStartCheck.IngredientPlan([0], [1], 1, selectionChanged: true));
        Assert.Equal(CraftStart.Click, CraftStartCheck.IngredientPlan([1], [1], 2));
        Assert.Equal(CraftStart.Reselect, CraftStartCheck.IngredientPlan([1], [1], 1, selectionChanged: true));
        Assert.Equal(CraftStart.Stop, CraftStartCheck.IngredientPlan([1], [1], 2, selectionChanged: true));
    }

    [Fact]
    public void A_changing_ingredient_plan_cannot_restart_the_solver_indefinitely()
    {
        Assert.Equal(CraftStart.Solve, CraftStartCheck.IngredientPlan([0], [1], 0));
        Assert.Equal(CraftStart.Solve, CraftStartCheck.IngredientPlan([1], [0], 1));
        Assert.Equal(CraftStart.Stop, CraftStartCheck.IngredientPlan([0], [1], 2));
        Assert.Equal(CraftStart.Click, CraftStartCheck.IngredientPlan([1], [1], 2));
        Assert.Equal(CraftStart.Click, CraftStartCheck.IngredientPlan(null, null, 2));
    }

    [Fact]
    public void Vintage_scale_mail_needs_a_specific_piece_even_when_the_quantity_is_full()
    {
        Assert.Equal(IngredientPick.Ready, CraftStartCheck.Pick(1, (1, 0), (1, 0), false));
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Wait, choice.Next(Start, Now));
        var picker = Start with { PickerId = 51 };
        Assert.Equal(GearAction.Select, choice.Next(picker, Now));
        Assert.Equal(GearAction.Wait, choice.Next(picker, Now));
        Assert.Equal(GearAction.Wait, choice.Next(Start, Now));
        Assert.Equal(GearAction.Ready, choice.Next(Start with { Unselected = false }, Now));
    }

    [Fact]
    public void The_locked_piece_is_still_available_in_its_bag_but_a_missing_or_reserved_one_is_not()
    {
        var mail = new GearStock(1, 0);
        Assert.Equal(1, mail.Available(false, reservedHq: 0, handInLimit: null));
        Assert.Equal(0, mail.Available(true, 0, null));
        Assert.Equal(0, default(GearStock).Available(false, 0, 1));
        Assert.Equal(0, mail.Available(false, 0, 0));
        Assert.Equal(0, new GearStock(0, 1).Available(true, 1, null));
        Assert.Equal(1, new GearStock(0, 2).Available(true, 1, null));
        Assert.Equal(0, new GearStock(0, 1).Available(true, 2, null));
    }

    [Fact]
    public void A_copy_in_the_armoury_or_equipped_excludes_automatic_opening_and_selection()
    {
        var outside = Start with { OtherStorageClear = false };
        Assert.Equal(GearAction.Manual, new GearIngredient().Next(outside, Now));
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Manual, choice.Next(outside with { PickerId = 51 }, Now));
        var selected = Start with { Unselected = false };
        var second = new GearIngredient();
        Assert.Equal(GearAction.Ready, second.Next(selected, Now));
        Assert.Equal(GearAction.Stop, second.Next(selected with { OtherStorageClear = false }, Now));
    }

    [Fact]
    public void Neither_click_can_happen_in_a_scene_and_waiting_cannot_extend_the_deadline()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Wait, choice.Next(Start with { Busy = true }, Now));
        Assert.Equal(GearAction.Open, choice.Next(Start, Now.AddSeconds(1)));
        var busy = Start with { PickerId = 51, Busy = true };
        Assert.Equal(GearAction.Wait, choice.Next(busy, Now.AddSeconds(2)));
        Assert.Equal(GearAction.Stop, choice.Next(busy, Now.AddSeconds(30)));
    }

    [Fact]
    public void A_late_picker_cannot_land_over_synthesis_or_be_answered_after_the_row_changed()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Manual, choice.Next(Start with { Unselected = false }, Now));
        Assert.Equal(GearAction.Manual, choice.Next(Start with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Stop, choice.Next(Start, Now.AddSeconds(60)));
    }

    [Fact]
    public void A_first_poll_after_submission_at_the_original_deadline_stops()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(Start with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Stop, choice.Next(Start, Now.AddSeconds(15)));
    }

    [Fact]
    public void The_trace_reports_a_busy_scene_and_a_disappearing_picker_without_repeating_frames()
    {
        var picker = new GearReading(false, Picker: 51, Visible: true, Ready: true, LabelVisible: true, LabelMatches: true);
        Assert.NotNull(picker.ChangeFrom(null));
        Assert.Null(picker.ChangeFrom(picker));
        var busy = picker with { Busy = true };
        Assert.Contains("scene busy True", busy.ChangeFrom(picker));
        var rebuilding = new GearReading(true, GearNotice.NotebookNotReady);
        Assert.Equal("NotebookNotReady, scene busy True", rebuilding.ChangeFrom(busy));
        Assert.Null(rebuilding.ChangeFrom(rebuilding));
        Assert.Contains("picker 51", busy.ChangeFrom(rebuilding));
        var hidden = busy with { Visible = false, Ready = false };
        Assert.Contains("visible False", hidden.ChangeFrom(busy));
        var closed = hidden with { Picker = 0, Nq = 1, LabelVisible = false };
        Assert.Contains("NQ/HQ 1/0", closed.ChangeFrom(hidden));
        Assert.Contains("scene busy False", (closed with { Busy = false }).ChangeFrom(closed));
        Assert.NotNull((closed with { LabelMatches = false }).ChangeFrom(closed));
    }

    [Fact]
    public void A_closed_log_before_choice_allows_one_reopen_after_a_short_wait()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Wait, choice.NotebookNotReady(Now));
        Assert.Equal(GearAction.Stop, choice.NotebookNotReady(Now.AddSeconds(3)));
        Assert.Equal(GearNotice.NotebookNotReady, choice.Notice);
        Assert.True(choice.TryReopen());
        Assert.False(choice.TryReopen());
    }

    [Fact]
    public void Rechecking_after_a_long_solve_gets_a_fresh_notebook_wait()
    {
        var choice = new GearIngredient();
        var filled = Start with { Unselected = false };
        Assert.Equal(GearAction.Ready, choice.Next(filled, Now));
        Assert.True(choice.PrepareAgain(true));
        Assert.Equal(GearAction.Wait, choice.NotebookNotReady(Now.AddMinutes(2)));
        Assert.Equal(GearAction.Ready, choice.Next(filled, Now.AddMinutes(2).AddSeconds(1)));
    }

    [Fact]
    public void Preparation_starts_a_fresh_notebook_wait_without_spending_the_reopen()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Ready, choice.Next(Start with { Unselected = false }, Now));
        Assert.Equal(GearAction.Wait, choice.NotebookNotReady(Now.AddSeconds(1)));
        Assert.True(choice.PrepareAgain(closedLog: false));
        var afterSolve = Now.AddSeconds(45);
        Assert.Equal(GearAction.Wait, choice.NotebookNotReady(afterSolve));
        Assert.Equal(GearAction.Stop, choice.NotebookNotReady(afterSolve.AddSeconds(3)));
        Assert.True(choice.TryReopen());
        Assert.False(choice.TryReopen());
    }

    [Fact]
    public void An_earlier_select_does_not_claim_a_new_choice_after_preparation()
    {
        var choice = new GearIngredient();
        var filled = Start with { Unselected = false };
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(Start with { PickerId = 51 }, Now));
        choice.SelectionSent(Mail.Item);
        Assert.Equal(GearAction.Ready, choice.Next(filled, Now));
        Assert.True(choice.PrepareAgain(true));
        Assert.Equal(GearAction.Open, choice.Next(Start, Now.AddMinutes(1)));
        Assert.Equal(GearAction.Manual, choice.Next(Start, Now.AddMinutes(1).AddSeconds(6)));
        Assert.Equal(GearAction.Ready, choice.Next(filled, Now.AddMinutes(1).AddSeconds(7)));
        Assert.False(choice.AutomaticSelection(FilledMail));
    }

    [Fact]
    public void Notebook_loading_waits_without_renewing_the_picker_deadline()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Wait, choice.NotebookNotReady(Now));
        Assert.Equal(GearAction.Open, choice.Next(Start, Now.AddSeconds(3)));
        Assert.Equal(GearAction.Wait, choice.NotebookNotReady(Now.AddSeconds(14)));
        Assert.Equal(GearAction.Wait, choice.NotebookNotReady(Now.AddSeconds(15)));
        Assert.Equal(GearAction.Stop, choice.Next(Start, Now.AddSeconds(18)));
        Assert.Equal(GearNotice.PickerTimeout, choice.Notice);
    }

    [Fact]
    public void An_unready_notebook_after_open_keeps_the_same_picker_request()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.False(choice.TryReopen());
        Assert.Equal(GearAction.Wait, choice.NotebookNotReady(Now.AddSeconds(1)));
        Assert.Equal(GearAction.Select, choice.Next(Start with { PickerId = 51 }, Now.AddSeconds(2)));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    public void The_submitted_picker_cannot_prove_a_manual_choice_if_storage_becomes_uncertain(int seconds)
    {
        var choice = new GearIngredient();
        var picker = Start with { PickerId = 51 };
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(picker, Now));
        if (seconds > 6) Assert.Equal(GearAction.Manual, choice.Next(picker, Now.AddSeconds(6)));
        Assert.Equal(GearAction.Stop, choice.Next(picker with { OtherStorageClear = false }, Now.AddSeconds(seconds)));
        Assert.Equal(GearNotice.UnsafePiece, choice.Notice);
    }

    [Fact]
    public void A_hidden_submitted_picker_cannot_reappear_as_proof_when_storage_changes()
    {
        var choice = new GearIngredient();
        var picker = Start with { PickerId = 51 };
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(picker, Now));
        Assert.Equal(GearAction.Manual, choice.Next(picker with { PickerReady = false }, Now.AddSeconds(6)));
        Assert.Equal(GearAction.Stop, choice.Next(picker with { OtherStorageClear = false }, Now.AddSeconds(7)));
    }

    [Fact]
    public void A_plain_row_already_filled_at_timeout_can_confirm_the_submitted_selection()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(Start with { PickerId = 51 }, Now));
        choice.SelectionSent(Mail.Item);
        var filled = Start with { PickerId = 51, PickerReady = false, PickerHidden = true, Unselected = false };
        Assert.Equal(GearAction.Wait, choice.Next(filled, Now.AddSeconds(3)));
        Assert.Equal(GearAction.Ready, choice.Next(filled, Now.AddSeconds(6)));
        Assert.True(choice.AutomaticSelection(FilledMail));
    }

    [Fact]
    public void Attribution_matches_the_sent_item_and_quality_against_the_filled_row()
    {
        // Replay a sent HQ selection for the diagnostic only. The live picker still protects HQ gear.
        var choice = new GearIngredient();
        var hq = FilledMail with { Nq = 0, Hq = 1 };
        Assert.False(choice.AutomaticSelection(hq));
        choice.SelectionSent(Mail.Item, highQuality: true);
        Assert.True(choice.AutomaticSelection(hq));
        Assert.False(choice.AutomaticSelection(FilledMail));
        Assert.False(choice.AutomaticSelection(hq with { Item = 5072 }));
        Assert.False(choice.AutomaticSelection(hq with { LabelVisible = true, LabelMatches = true }));
        choice.SelectionSent(Mail.Item);
        Assert.False(choice.AutomaticSelection(hq));
        Assert.False(choice.AutomaticSelection(FilledMail with { Nq = 0 }));
        Assert.True(choice.AutomaticSelection(FilledMail));
    }

    [Fact]
    public void A_player_NQ_fill_after_an_empty_handoff_is_not_the_unanswered_select()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(Start with { PickerId = 51 }, Now));
        choice.SelectionSent(Mail.Item);
        Assert.Equal(GearAction.Manual, choice.Next(Start, Now.AddSeconds(6)));
        Assert.Equal(GearAction.Ready, choice.Next(Start with { Unselected = false }, Now.AddSeconds(7)));
        Assert.False(choice.AutomaticSelection(FilledMail));
    }

    [Fact]
    public void The_plain_mail_can_be_filled_after_a_mapped_picker_stops_responding()
    {
        var choice = new GearIngredient();
        var empty = Start with { SelectionFits = false };
        var picker = empty with { PickerId = 51 };
        Assert.Equal(GearAction.Open, choice.Next(empty, Now));
        Assert.Equal(GearAction.Select, choice.Next(picker, Now.AddMilliseconds(129)));
        choice.SelectionSent(Mail.Item);
        var hidden = picker with { PickerReady = false, PickerHidden = true };
        Assert.Equal(GearAction.Manual, choice.Next(hidden, Now.AddMilliseconds(5233)));
        var filled = Start with { Unselected = false, PickerReady = false, PickerHidden = true };
        Assert.Equal(GearAction.Ready, choice.Next(filled with { PickerId = 51 }, Now.AddSeconds(6)));
        Assert.Equal(GearAction.Ready, choice.Next(filled with { PickerId = 51 }, Now.AddSeconds(6.5)));
        Assert.Equal(GearAction.Ready, choice.Next(filled, Now.AddSeconds(7)));
        Assert.False(choice.AutomaticSelection(FilledMail)); // The picker was already hidden and still empty at handoff.
        Assert.True(choice.PrepareAgain(closedLog: false));
        Assert.Equal(GearAction.Ready, choice.Next(filled with { PickerId = 51 }, Now.AddSeconds(8)));
    }

    [Theory]
    [InlineData(true, 51)]
    [InlineData(false, 51)]
    [InlineData(false, 52)]
    public void A_fresh_player_picker_can_replace_the_stale_plain_binding(bool readyAtHandoff, ushort remaining)
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(Start with { PickerId = 51 }, Now));
        choice.SelectionSent(Mail.Item);
        Assert.Equal(GearAction.Manual, choice.Next(Start with { PickerId = 51, PickerReady = readyAtHandoff, PickerHidden = !readyAtHandoff }, Now.AddSeconds(6)));
        Assert.Equal(GearAction.Manual, choice.Next(Start with { PickerId = 52 }, Now.AddSeconds(7)));
        var filled = Start with { PickerId = remaining, PickerReady = false, PickerHidden = true, Unselected = false };
        Assert.Equal(GearAction.Ready, choice.Next(filled, Now.AddSeconds(8)));
        Assert.Equal(GearAction.Ready, choice.Next(filled, Now.AddSeconds(9)));
        Assert.False(choice.AutomaticSelection(FilledMail));
    }

    [Fact]
    public void The_plain_handoff_never_accepts_an_unsafe_or_changed_piece_and_explains_a_stop()
    {
        var empty = Start with { SelectionFits = false };
        var picker = empty with { PickerId = 51 };
        var filled = Start with { Unselected = false };
        foreach (var invalid in new[] { filled with { HighQuality = true }, filled with { OtherStorageClear = false },
                     filled with { SelectionFits = false }, filled with { NqAllowed = false } })
        {
            var choice = new GearIngredient();
            Assert.Equal(GearAction.Open, choice.Next(empty, Now));
            Assert.Equal(GearAction.Select, choice.Next(picker, Now.AddSeconds(1)));
            Assert.Equal(GearAction.Manual, choice.Next(picker with { PickerReady = false }, Now.AddSeconds(6)));
            Assert.Equal(GearAction.Manual, choice.Next(invalid, Now.AddSeconds(7)));
            var saved = Start.Copies[0] with { Piece = MailPiece with { InGearset = true } };
            Assert.Equal(GearAction.Stop, choice.Next(filled with { Copies = [saved] }, Now.AddSeconds(8)));
            Assert.Equal(GearNotice.StockChanged, choice.Notice);
        }
    }

    [Fact]
    public void The_original_picker_still_visible_at_handoff_does_not_make_a_late_select_manual()
    {
        var choice = new GearIngredient();
        var picker = Start with { PickerId = 51 };
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(picker, Now));
        choice.SelectionSent(Mail.Item);
        Assert.Equal(GearAction.Manual, choice.Next(picker, Now.AddSeconds(6)));
        Assert.Equal(GearAction.Ready, choice.Next(Start with { Unselected = false }, Now.AddSeconds(7)));
        Assert.True(choice.AutomaticSelection(FilledMail));
    }

    [Fact]
    public void A_stalled_submission_hands_off_once_and_does_not_extend_the_player_deadline()
    {
        var choice = new GearIngredient();
        var picker = Start with { PickerId = 51 };
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(picker, Now.AddSeconds(1)));
        Assert.Equal(GearAction.Wait, choice.Next(picker, Now.AddSeconds(5)));
        Assert.Equal(GearAction.Manual, choice.Next(picker, Now.AddSeconds(6)));
        Assert.Equal(GearAction.Manual, choice.Next(picker, Now.AddSeconds(20)));
        Assert.Equal(GearAction.Stop, choice.Next(picker, Now.AddSeconds(66)));
    }

    [Fact]
    public void A_manual_choice_cannot_be_transferred_to_another_piece_or_quality()
    {
        var copy = Start.Copies[0] with { Piece = MailPiece with { InGearset = true } };
        var manual = Start with { NqAllowed = false, Copies = [copy] };
        var selected = manual with { Unselected = false };
        foreach (var changed in new[] { selected with { HighQuality = true },
                     selected with { Copies = [copy with { Slot = 10 }] }, selected with { Copies = [copy with { Bag = 2 }] },
                     selected with { Copies = [copy with { Glamour = 123 }] }, selected with { Copies = [] } })
        {
            var choice = new GearIngredient();
            Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
            Assert.Equal(GearAction.Ready, choice.Next(selected, Now));
            Assert.Equal(GearAction.Stop, choice.Next(changed, Now));
        }
    }

    [Fact]
    public void Cancelling_a_manual_choice_cannot_approve_a_late_automatic_selection()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(Start with { PickerId = 60 }, Now));
        var guarded = Start with { OtherStorageClear = false };
        Assert.Equal(GearAction.Manual, choice.Next(guarded, Now.AddSeconds(6)));
        Assert.Equal(GearAction.Manual, choice.Next(guarded with { PickerId = 61 }, Now.AddSeconds(7)));
        Assert.Equal(GearAction.Manual, choice.Next(guarded, Now.AddSeconds(8)));
        Assert.Equal(GearAction.Manual, choice.Next(guarded with { Unselected = false }, Now.AddSeconds(8.5)));
    }

    [Fact]
    public void Cancelling_during_a_scene_ends_the_choice_after_the_grace()
    {
        var choice = new GearIngredient();
        var manual = Start with { NqAllowed = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Manual, choice.Next(manual with { Busy = true }, Now));
        Assert.Equal(GearAction.Stop, choice.Next(manual with { Busy = true }, Now.AddSeconds(2.5)));
        Assert.Equal(GearNotice.Cancelled, choice.Notice);
    }

    [Fact]
    public void A_closed_empty_picker_reports_cancellation_without_waiting_out_the_minute()
    {
        var choice = new GearIngredient();
        var manual = Start with { NqAllowed = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Manual, choice.Next(manual, Now.AddSeconds(1)));
        Assert.Equal(GearAction.Stop, choice.Next(manual, Now.AddSeconds(4)));
        Assert.Equal(GearNotice.Cancelled, choice.Notice);
    }

    [Fact]
    public void Tell_the_player_to_clear_an_unverified_preselection_before_choosing()
    {
        var choice = new GearIngredient();
        var manual = Start with { NqAllowed = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { Unselected = false }, Now));
        Assert.Equal(GearNotice.ClearFirst, choice.Notice);
        Assert.Equal(GearAction.Manual, choice.Next(manual, Now));
        Assert.Equal(GearNotice.None, choice.Notice);
    }

    [Fact]
    public void Confirmed_gear_allows_time_for_each_other_ingredient_and_identifies_a_busy_scene()
    {
        var choice = new GearIngredient();
        var selected = Start with { Unselected = false };
        Assert.Equal(GearAction.Ready, choice.Next(selected, Now));
        choice.ExtendInputDeadline(Now.AddSeconds(25));
        Assert.Equal(GearAction.Ready, choice.Next(selected, Now.AddSeconds(35)));
        Assert.Equal(GearAction.Wait, choice.Next(selected with { Busy = true }, Now.AddSeconds(40)));
        Assert.Equal(GearAction.Stop, choice.Next(selected with { Busy = true }, Now.AddSeconds(56)));
        Assert.Equal(GearNotice.SceneBusy, choice.Notice);
    }

    [Fact]
    public void A_picker_that_did_not_respond_hands_control_to_the_player_once_without_another_click()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Manual, choice.Next(Start, Now.AddSeconds(6)));
        Assert.Equal(GearAction.Manual, choice.Next(Start with { PickerId = 51 }, Now.AddSeconds(7)));
        Assert.Equal(GearAction.Ready, choice.Next(Start with { Unselected = false }, Now.AddSeconds(8)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void When_the_picker_is_unrecognised_only_an_unchanged_plain_row_can_be_completed_by_hand(bool clear)
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Manual, choice.Next(Start, Now.AddSeconds(6)));
        var selected = Start with { Unselected = false, OtherStorageClear = clear };
        Assert.Equal(clear ? GearAction.Ready : GearAction.Manual, choice.Next(selected, Now.AddSeconds(7)));
    }

    [Fact]
    public void Confirmation_just_before_the_deadline_leaves_time_for_the_other_ingredients()
    {
        var choice = new GearIngredient();
        var manual = Start with { NqAllowed = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        var chosen = manual with { Unselected = false };
        Assert.Equal(GearAction.Ready, choice.Next(chosen, Now.AddSeconds(59.9)));
        Assert.Equal(GearAction.Ready, choice.Next(chosen, Now.AddSeconds(60.1)));
        Assert.Equal(GearAction.Wait, choice.Next(chosen with { Busy = true }, Now.AddSeconds(61)));
        Assert.Equal(GearAction.Stop, choice.Next(chosen with { Busy = true }, Now.AddSeconds(100)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_manual_quality_is_fixed_when_the_picker_closes_even_during_a_scene(bool changed)
    {
        var choice = new GearIngredient();
        var manual = Start with { NqAllowed = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        var chosen = manual with { Unselected = false };
        Assert.Equal(GearAction.Wait, choice.Next(chosen with { Busy = true }, Now.AddSeconds(59.5)));
        Assert.Equal(changed ? GearAction.Stop : GearAction.Ready,
            choice.Next(chosen with { HighQuality = changed }, Now.AddSeconds(changed ? 59.9 : 60.1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(52)]
    public void A_picker_seen_during_a_scene_may_not_disappear_or_be_replaced_before_submission(int replacement)
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Wait, choice.Next(Start with { PickerId = 51, Busy = true }, Now));
        Assert.Equal(GearAction.Stop, choice.Next(Start with { PickerId = (ushort)replacement }, Now));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_manual_choice_can_be_observed_during_a_scene_but_the_worker_does_not_click(bool busyWhenOpened)
    {
        var choice = new GearIngredient();
        var manual = Start with { NqAllowed = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual with { Busy = busyWhenOpened, PickerId = 51 }, Now));
        var chosen = manual with { Unselected = false };
        Assert.Equal(GearAction.Wait, choice.Next(chosen with { Busy = true }, Now.AddSeconds(1)));
        Assert.Equal(GearAction.Ready, choice.Next(chosen, Now.AddSeconds(32)));
        Assert.Equal(GearAction.Stop, choice.Next(chosen, Now.AddSeconds(60)));
    }

    [Fact]
    public void A_hidden_or_loading_picker_is_neither_clicked_nor_proof_of_a_manual_choice()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        var loading = Start with { PickerId = 51, PickerReady = false };
        Assert.Equal(GearAction.Wait, choice.Next(loading, Now));
        Assert.Equal(GearAction.Select, choice.Next(loading with { PickerReady = true }, Now));
        var manual = new GearIngredient();
        Assert.Equal(GearAction.Manual, manual.Next(loading with { NqAllowed = false }, Now));
        Assert.Equal(GearAction.Manual, manual.Next(Start with { NqAllowed = false, Unselected = false }, Now));
    }

    [Fact]
    public void Never_answer_a_pre_existing_picker_or_one_after_the_recipe_or_window_changed()
    {
        var picker = Start with { PickerId = 51 };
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
        var manual = Start with { NqAllowed = false };
        Assert.Equal(GearAction.Manual, choice.Next(manual, Now));
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Manual, choice.Next(manual, Now)); // cancelled
        Assert.Equal(GearAction.Manual, choice.Next(manual with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Ready, choice.Next(manual with { Unselected = false }, Now));
        Assert.Equal(GearAction.Stop, choice.Next(manual with { Unselected = false, SelectionFits = false }, Now));
    }

    [Fact]
    public void The_player_can_correct_a_rejected_normal_quality_selection_in_the_picker()
    {
        var choice = new GearIngredient();
        var wrong = Start with { NqAllowed = false, Unselected = false, SelectionFits = false };
        Assert.Equal(GearAction.Manual, choice.Next(wrong, Now));
        Assert.Equal(GearAction.Manual, choice.Next(wrong with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Ready, choice.Next(wrong with { HighQuality = true, SelectionFits = true }, Now));
    }

    [Theory]
    [InlineData(true, 1, 1, "HQ")]
    [InlineData(false, 0, 1, "HQ")]
    [InlineData(false, 1, 0, "NQ")]
    [InlineData(true, 1, 0, "NQ")]
    [InlineData(false, 1, 1, null)]
    public void The_prompt_respects_the_plan_and_the_unreserved_copies(bool requireHq, int nq, int hq, string? quality)
    {
        var prompt = GearIngredient.Prompt("Mail", (nq, hq), requireHq);
        Assert.Contains("Mail", prompt);
        if (quality == null)
        {
            Assert.DoesNotContain("HQ", prompt);
            Assert.DoesNotContain("NQ", prompt);
        }
        else Assert.Contains(quality, prompt);
    }

    [Fact]
    public void An_unsafe_copy_appearing_after_open_cannot_be_chosen_even_if_it_disappears_again()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        var picker = Start with { PickerId = 51 };
        Assert.Equal(GearAction.Manual, choice.Next(picker with { NqAllowed = false }, Now));
        Assert.Equal(GearAction.Manual, choice.Next(picker, Now));
        Assert.Equal(GearAction.Stop, choice.Next(picker, Now.AddSeconds(61)));
    }

    [Fact]
    public void A_closed_picker_is_not_proof_and_a_confirmed_piece_is_rechecked_before_start()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(Start with { PickerId = 51 }, Now));
        var selected = Start with { Unselected = false };
        Assert.Equal(GearAction.Wait, choice.Next(selected with { SelectionFits = false }, Now));
        Assert.Equal(GearAction.Ready, choice.Next(selected, Now));
        Assert.Equal(GearAction.Stop, choice.Next(selected with { NqAllowed = false }, Now));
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
    public void One_saved_piece_or_HQ_copy_makes_the_whole_picker_manual_regardless_of_order()
    {
        var plain = Start.Copies[0];
        foreach (var piece in new[] { MailPiece with { InGearset = true }, MailPiece with { NormalQuality = false } })
        {
            var other = plain with { Slot = 10, Piece = piece };
            foreach (var copies in new[] { new[] { plain, other }, new[] { other, plain } })
            {
                var choice = new GearIngredient();
                var mixed = Start with { Copies = copies };
                Assert.Equal(GearAction.Manual, choice.Next(mixed, Now));
                Assert.Equal(GearAction.Manual, choice.Next(mixed with { PickerId = 51 }, Now));
            }
        }
    }

    [Fact]
    public void Selecting_an_unreserved_piece_while_the_picker_locks_it_still_needs_live_counts_before_synthesis()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(Start, Now));
        Assert.Equal(GearAction.Select, choice.Next(Start with { PickerId = 51, SelectionFits = false }, Now));
        var selected = Start with { Unselected = false };
        Assert.Equal(GearAction.Wait, choice.Next(selected with { SelectionFits = false }, Now));
        Assert.Equal(GearAction.Ready, choice.Next(selected, Now));
    }

    [Fact]
    public void A_protected_preselection_or_an_unobserved_change_does_not_consent_to_consuming_it()
    {
        var choice = new GearIngredient();
        var selected = Start with { Unselected = false, NqAllowed = false };
        Assert.Equal(GearAction.Manual, choice.Next(selected, Now));
        Assert.Equal(GearAction.Manual, choice.Next(selected with { PickerId = 51 }, Now));
        Assert.Equal(GearAction.Manual, choice.Next(selected, Now));
        Assert.Equal(GearAction.Stop, choice.Next(selected, Now.AddSeconds(60)));
    }

    // 2026-12-18 report, Vintage Buckler (recipe 1241) and Vintage Haubergeon (recipe 1248): the readings below are the logged ones.
    private static readonly GearSlot Buckler = new(1241, 0, 2227, 7);
    private static readonly GearCopy[] OneBuckler = [new GearCopy(0, 3, MailPiece, 0, 0, 0, default, default, default)];

    // One plain NQ Notched Buckler in the bags, as in the report.
    private static GearFrame FromReading(GearReading r) => GearFrame.From(Buckler, OneBuckler, r, (1, 0), false, true);
    private static readonly GearReading Leftover = new(false, Picker: 10, LabelVisible: true, LabelMatches: true, Item: 2227);

    [Fact]
    public void A_row_the_game_filled_after_our_select_is_selected_although_its_label_node_stays_visible()
    {
        // After Select the label node stayed visible and only its text changed; the game's counts read 1/0.
        var empty = new GearReading(false, LabelVisible: true, LabelMatches: true, Item: 2227);
        var open = empty with { Picker = 10, Visible = true, Ready = true };
        var filled = new GearReading(false, Picker: 10, LabelVisible: true, LabelMatches: false, Nq: 1, Item: 2227);
        Assert.True(empty.RowEmpty);
        Assert.False(filled.RowEmpty);
        Assert.True((filled with { LabelMatches = true }).RowEmpty); // the label still says "Unselected": not proven, keep waiting
        Assert.False((filled with { LabelVisible = false }).RowEmpty);

        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(FromReading(empty), Now));
        Assert.Equal(GearAction.Select, choice.Next(FromReading(open), Now.AddMilliseconds(125)));
        choice.SelectionSent(2227);
        Assert.Equal(GearAction.Wait, choice.Next(FromReading(filled), Now.AddMilliseconds(190)));
        Assert.Equal(GearAction.Ready, choice.Next(FromReading(filled), Now.AddMilliseconds(5250)));
        Assert.True(choice.AutomaticSelection(filled));
    }

    [Fact]
    public void A_hidden_picker_left_bound_by_an_earlier_craft_does_not_hand_a_plain_piece_to_the_player()
    {
        // Haubergeon: picker 10 from the earlier craft is still bound but hidden, the row is empty.
        var leftover = new GearReading(false, Picker: 10, LabelVisible: true, LabelMatches: true, Item: 2227);
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(FromReading(leftover), Now));
        Assert.Equal(GearAction.Wait, choice.Next(FromReading(leftover), Now.AddMilliseconds(100)));
        Assert.Equal(GearAction.Select, choice.Next(FromReading(leftover with { Visible = true, Ready = true }), Now.AddMilliseconds(200)));
        choice.SelectionSent(2227);
        var filled = leftover with { LabelMatches = false, Nq = 1 };
        Assert.Equal(GearAction.Ready, choice.Next(FromReading(filled), Now.AddMilliseconds(300)));
        Assert.True(choice.AutomaticSelection(filled));

        // Buckler retry: the earlier Select already filled the row, the picker is still bound.
        Assert.Equal(GearAction.Ready, new GearIngredient().Next(FromReading(filled), Now));
    }

    [Fact]
    public void A_leftover_picker_still_hands_over_when_the_picker_is_ready_or_the_piece_is_not_plain()
    {
        var leftover = new GearReading(false, Picker: 10, LabelVisible: true, LabelMatches: true, Item: 2227);
        // A ready picker may be one the player opened.
        Assert.Equal(GearAction.Manual, new GearIngredient().Next(FromReading(leftover with { Visible = true, Ready = true }), Now));
        // A copy outside the bags is never chosen for the player.
        Assert.Equal(GearAction.Manual, new GearIngredient().Next(FromReading(leftover) with { OtherStorageClear = false }, Now));
        // Our own Select doesn't make a later picker of the same craft stale before it answers.
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(FromReading(leftover with { Picker = 0 }), Now));
        Assert.Equal(GearAction.Select, choice.Next(FromReading(leftover with { Visible = true, Ready = true }), Now.AddMilliseconds(100)));
        choice.SelectionSent(2227);
        Assert.Equal(GearAction.Wait, choice.Next(FromReading(leftover), Now.AddMilliseconds(200)));
    }

    [Fact]
    public void A_picker_still_loading_on_the_first_look_is_not_taken_for_a_leftover()
    {
        // It may be the player's, or ours from before a replan: never send a second Open into it.
        Assert.Equal(GearAction.Manual, new GearIngredient().Next(FromReading(Leftover with { Visible = true }), Now));
    }

    [Fact]
    public void A_leftover_picker_stays_ignored_when_our_own_picker_gets_another_id()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(FromReading(Leftover), Now));
        Assert.Equal(GearAction.Select, choice.Next(FromReading(Leftover with { Picker = 11, Visible = true, Ready = true }), Now.AddMilliseconds(100)));
        choice.SelectionSent(2227);
        var filled = Leftover with { Picker = 11, LabelMatches = false, Nq = 1 };
        Assert.Equal(GearAction.Wait, choice.Next(FromReading(filled), Now.AddMilliseconds(200)));
        Assert.Equal(GearAction.Ready, choice.Next(FromReading(filled), Now.AddSeconds(5.2)));
        Assert.True(choice.Ignores(10) && choice.Ignores(11));
        // The reader may then find the leftover binding again: it is still not an open picker.
        Assert.Equal(GearAction.Ready, choice.Next(FromReading(filled with { Picker = 10 }), Now.AddSeconds(5.3)));
    }

    [Fact]
    public void After_an_unanswered_select_into_a_reused_leftover_the_players_own_pick_is_recognised()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(FromReading(Leftover), Now));
        Assert.Equal(GearAction.Select, choice.Next(FromReading(Leftover with { Visible = true, Ready = true }), Now.AddMilliseconds(100)));
        choice.SelectionSent(2227);
        Assert.Equal(GearAction.Wait, choice.Next(FromReading(Leftover), Now.AddMilliseconds(200)));
        Assert.Equal(GearAction.Manual, choice.Next(FromReading(Leftover), Now.AddSeconds(6)));
        Assert.Equal(GearAction.Manual, choice.Next(FromReading(Leftover with { Visible = true, Ready = true }), Now.AddSeconds(8)));
        var picked = Leftover with { LabelMatches = false, Nq = 1 };
        Assert.Equal(GearAction.Ready, choice.Next(FromReading(picked), Now.AddSeconds(9)));
        Assert.False(choice.AutomaticSelection(picked));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_recheck_that_finds_the_row_emptied_meets_a_hidden_leftover_like_a_first_look(bool leftoverBefore)
    {
        var choice = new GearIngredient();
        var filled = Leftover with { LabelMatches = false, Nq = 1 };
        if (leftoverBefore)
            Assert.Equal(GearAction.Ready, choice.Next(FromReading(filled), Now)); // the Buckler retry
        else
        {
            Assert.Equal(GearAction.Open, choice.Next(FromReading(Leftover with { Picker = 0 }), Now));
            Assert.Equal(GearAction.Select, choice.Next(FromReading(Leftover with { Visible = true, Ready = true }), Now.AddMilliseconds(100)));
            choice.SelectionSent(2227);
            Assert.Equal(GearAction.Ready, choice.Next(FromReading(filled), Now.AddSeconds(5.2)));
        }
        Assert.True(choice.PrepareAgain(closedLog: true)); // food closes the log
        var later = Now.AddMinutes(1);
        Assert.Equal(GearAction.Open, choice.Next(FromReading(Leftover), later));
        Assert.Equal(GearAction.Select, choice.Next(FromReading(Leftover with { Visible = true, Ready = true }), later.AddMilliseconds(100)));
        choice.SelectionSent(2227);
        Assert.Equal(GearAction.Ready, choice.Next(FromReading(filled), later.AddMilliseconds(300)));
    }

    [Fact]
    public void A_shown_picker_with_the_leftovers_id_after_a_recheck_is_the_players_and_gets_no_callback()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(FromReading(Leftover), Now));
        Assert.Equal(GearAction.Select, choice.Next(FromReading(Leftover with { Visible = true, Ready = true }), Now.AddMilliseconds(100)));
        choice.SelectionSent(2227);
        Assert.Equal(GearAction.Ready, choice.Next(FromReading(Leftover with { LabelMatches = false, Nq = 1 }), Now.AddMilliseconds(200)));
        Assert.True(choice.PrepareAgain(closedLog: true));
        // The game reuses id 10 for the picker the player is opening.
        Assert.Equal(GearAction.Manual, choice.Next(FromReading(Leftover with { Visible = true }), Now.AddMinutes(1)));
        Assert.Equal(GearAction.Manual, choice.Next(FromReading(Leftover with { Visible = true, Ready = true }), Now.AddMinutes(1).AddMilliseconds(100)));
    }

    [Fact]
    public void The_players_own_pick_is_recognised_although_their_picker_stays_bound_after_it()
    {
        var choice = new GearIngredient();
        var players = Leftover with { Picker = 20, Visible = true, Ready = true };
        Assert.Equal(GearAction.Manual, choice.Next(FromReading(players), Now));
        var picked = players with { Visible = false, Ready = false, LabelMatches = false, Nq = 1 };
        Assert.Equal(GearAction.Ready, choice.Next(FromReading(picked), Now.AddSeconds(3)));
        Assert.False(choice.AutomaticSelection(picked));
    }

    [Fact]
    public void A_players_high_quality_pick_is_recognised_and_kept_through_a_recheck_while_their_picker_stays_bound()
    {
        static GearFrame HqOnly(GearReading r) => GearFrame.From(Buckler, OneBuckler, r, (0, 1), false, true);
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Manual, choice.Next(HqOnly(Leftover), Now)); // never chosen for the player
        Assert.Equal(GearAction.Manual, choice.Next(HqOnly(Leftover with { Visible = true, Ready = true }), Now.AddSeconds(2)));
        var picked = Leftover with { LabelMatches = false, Hq = 1 };
        Assert.Equal(GearAction.Ready, choice.Next(HqOnly(picked), Now.AddSeconds(3)));
        Assert.True(choice.PrepareAgain(closedLog: false)); // food, then the solve
        Assert.Equal(GearAction.Ready, choice.Next(HqOnly(picked), Now.AddSeconds(30)));
    }

    [Fact]
    public void Closing_the_players_picker_without_a_pick_is_a_cancellation_not_a_minute_long_wait()
    {
        static GearFrame HqOnly(GearReading r) => GearFrame.From(Buckler, OneBuckler, r, (0, 1), false, true);
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Manual, choice.Next(HqOnly(Leftover with { Visible = true, Ready = true }), Now));
        Assert.Equal(GearAction.Manual, choice.Next(HqOnly(Leftover), Now.AddSeconds(1)));
        Assert.Equal(GearAction.Stop, choice.Next(HqOnly(Leftover), Now.AddSeconds(3.5)));
        Assert.Equal(GearNotice.Cancelled, choice.Notice);
    }

    [Fact]
    public void A_shown_picker_after_our_pick_may_change_the_piece_so_synthesis_waits()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(FromReading(Leftover with { Picker = 0 }), Now));
        Assert.Equal(GearAction.Select, choice.Next(FromReading(Leftover with { Visible = true, Ready = true }), Now.AddMilliseconds(100)));
        choice.SelectionSent(2227);
        var filled = Leftover with { LabelMatches = false, Nq = 1 };
        Assert.Equal(GearAction.Ready, choice.Next(FromReading(filled), Now.AddSeconds(5.2)));
        // The player reopens picker 10: shown, still loading.
        Assert.NotEqual(GearAction.Ready, choice.Next(FromReading(filled with { Visible = true }), Now.AddSeconds(5.3)));
    }

    [Fact]
    public void A_recheck_keeps_ignoring_every_picker_it_has_seen_answered()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(FromReading(Leftover), Now));
        Assert.Equal(GearAction.Select, choice.Next(FromReading(Leftover with { Picker = 11, Visible = true, Ready = true }), Now.AddMilliseconds(100)));
        choice.SelectionSent(2227);
        Assert.Equal(GearAction.Ready, choice.Next(FromReading(Leftover with { Picker = 11, LabelMatches = false, Nq = 1 }), Now.AddSeconds(5.2)));
        Assert.True(choice.PrepareAgain(closedLog: true));
        Assert.Equal(GearAction.Open, choice.Next(FromReading(Leftover), Now.AddMinutes(1)));
        Assert.True(choice.Ignores(10) && choice.Ignores(11));
    }

    // 2026-12-20 owner decision: an HQ piece the run itself crafted may be picked for the player; HQ pieces the player
    // already had stay theirs to choose. Every copy in the bags must be such a piece, so the picker's first row is one.
    private static readonly GearPiece RunHqPiece = MailPiece with { NormalQuality = false, HighQuality = true };
    private const ulong Crafter = 77;
    private static readonly GearCopy[] OneRunHq = [new GearCopy(0, 4, RunHqPiece, 1, Crafter, 0, default, default, default)];
    private static GearFrame RunHqFrame(GearReading r, int runHqUnused = 1, GearCopy[]? copies = null)
    {
        copies ??= OneRunHq;
        return GearFrame.From(Buckler, copies, r, (0, copies.Length), false, true, runHqUnused, Crafter);
    }

    /// <summary>Inventory counting off: one of the pieces is the player's, and the picker's first row can be that one.</summary>
    [Theory]
    [InlineData(Crafter, true, true)] // both by the player's own hand: one is like the other
    [InlineData(5ul, true, false)]
    [InlineData(5ul, false, true)] // nothing of the player's among them
    public void A_piece_by_another_maker_is_not_picked_blindly_when_one_of_them_is_the_players(ulong maker, bool playersAmong, bool plain)
    {
        var piece = OneBuckler[0];
        GearCopy[] copies = [piece with { Maker = Crafter }, piece with { Slot = 9, Maker = maker }];
        var frame = GearFrame.From(Buckler, copies, Leftover, (1, 0), false, true, playersAmong: playersAmong);
        Assert.Equal(plain, frame.Plain);
    }

    [Fact]
    public void An_HQ_piece_the_run_crafted_is_picked_and_confirmed_although_the_picker_stays_bound()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(RunHqFrame(Leftover), Now));
        Assert.Equal(GearAction.Select, choice.Next(RunHqFrame(Leftover with { Visible = true, Ready = true }), Now.AddMilliseconds(100)));
        choice.SelectionSent(2227, highQuality: true);
        var picked = Leftover with { LabelMatches = false, Hq = 1 };
        Assert.Equal(GearAction.Ready, choice.Next(RunHqFrame(picked), Now.AddMilliseconds(200)));
        Assert.True(choice.AutomaticSelection(picked));
    }

    [Fact]
    public void HQ_pieces_the_player_already_had_are_never_picked_for_them()
    {
        GearCopy[] two = [OneRunHq[0], OneRunHq[0] with { Slot = 5 }];
        GearCopy[] signedByAnother = [OneRunHq[0] with { Maker = 78 }];
        foreach (var frame in new[] { RunHqFrame(Leftover, runHqUnused: 0), RunHqFrame(Leftover, runHqUnused: 1, two),
                     RunHqFrame(Leftover, runHqUnused: 1, signedByAnother) })
            Assert.Equal(GearAction.Manual, new GearIngredient().Next(frame, Now));
    }

    [Fact]
    public void A_run_crafted_HQ_piece_that_was_worn_melded_or_saved_is_not_picked()
    {
        foreach (var piece in new[] { RunHqPiece with { InGearset = true }, RunHqPiece with { Melded = true },
                     RunHqPiece with { Spiritbond = 100 }, RunHqPiece with { HighQuality = false } })
            Assert.Equal(GearAction.Manual, new GearIngredient().Next(RunHqFrame(Leftover, copies: [OneRunHq[0] with { Piece = piece }]), Now));
    }

    [Fact]
    public void A_row_that_does_not_fill_with_the_HQ_piece_after_our_pick_goes_to_the_player()
    {
        var choice = new GearIngredient();
        Assert.Equal(GearAction.Open, choice.Next(RunHqFrame(Leftover), Now));
        Assert.Equal(GearAction.Select, choice.Next(RunHqFrame(Leftover with { Visible = true, Ready = true }), Now.AddMilliseconds(100)));
        choice.SelectionSent(2227, highQuality: true);
        var wrong = Leftover with { LabelMatches = false, Nq = 1 };
        Assert.Equal(GearAction.Wait, choice.Next(RunHqFrame(wrong), Now.AddSeconds(1)));
        Assert.Equal(GearAction.Manual, choice.Next(RunHqFrame(wrong), Now.AddSeconds(6)));
    }
}
