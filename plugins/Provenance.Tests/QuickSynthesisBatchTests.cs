using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class QuickSynthesisBatchTests
{
    private static readonly DateTime T0 = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

    private static QuickView Log(double at, int bag = 10) => new(T0.AddSeconds(at), NoteReady: true, ButtonEnabled: true,
        DialogOpen: false, WindowOpen: false, Made: -1, Size: -1, Busy: false, Bag: bag, Stop: false, MaterialsUsed: false, HqMaterialsUsed: false);

    [Fact]
    public void A_full_batch_clicks_the_button_sends_the_count_closes_the_window_and_counts_the_bags()
    {
        var batch = new QuickSynthesisBatch(count: 5, yield: 2, bagBefore: 10, T0);
        Assert.Equal(QuickAction.ClickQuickSynthesis, batch.Next(Log(0)).Action);
        Assert.Equal(QuickAction.Wait, batch.Next(Log(0.5)).Action);
        var confirm = batch.Next(Log(1) with { DialogOpen = true });
        Assert.Equal(QuickAction.Confirm, confirm.Action);
        Assert.Equal(5, confirm.Count);
        Assert.Equal(QuickAction.Wait, batch.Next(Log(2) with { WindowOpen = true, Made = 0, Size = 5 }).Action);
        Assert.Equal(QuickAction.Wait, batch.Next(Log(5) with { WindowOpen = true, Made = 2, Size = 5, Bag = 14 }).Action);
        Assert.Equal(QuickAction.Close, batch.Next(Log(12) with { WindowOpen = true, Made = 5, Size = 5, Bag = 20 }).Action);
        Assert.Equal(QuickAction.Wait, batch.Next(Log(12.5) with { Bag = 20 }).Action); // the bags settle a moment
        var done = batch.Next(Log(13.5) with { Bag = 20 });
        Assert.Equal(QuickAction.Done, done.Action);
        Assert.Equal(5, done.Count);
    }

    [Fact]
    public void A_button_still_disabled_after_two_seconds_crafts_normally_with_nothing_used()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        Assert.Equal(QuickAction.Wait, batch.Next(Log(0) with { ButtonEnabled = false }).Action);
        Assert.Equal(QuickAction.Wait, batch.Next(Log(1.5) with { NoteReady = false }).Action);
        Assert.Equal(QuickAction.NotStarted, batch.Next(Log(2.5) with { ButtonEnabled = false }).Action);
    }

    [Fact]
    public void A_stop_right_after_the_click_waits_for_the_dialog_and_cancels_it()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        batch.Next(Log(0));
        Assert.Equal(QuickAction.Wait, batch.Next(Log(0.2) with { Stop = true }).Action);
        Assert.Equal(QuickAction.CancelDialog, batch.Next(Log(0.5) with { DialogOpen = true, Stop = true }).Action);
        Assert.Equal(QuickAction.NotStarted, batch.Next(Log(1) with { Stop = true }).Action);
    }

    [Fact]
    public void A_count_dialog_that_was_open_already_is_left_to_the_player()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        Assert.Equal(QuickAction.Doubt, batch.Next(Log(0) with { DialogOpen = true }).Action);
        Assert.False(batch.Clicked);
    }

    [Fact]
    public void Materials_that_no_longer_cover_the_whole_batch_send_no_count()
    {
        var before = new QuickSynthesisBatch(5, 1, 10, T0);
        Assert.Equal(QuickAction.NotStarted, before.Next(Log(0) with { MaterialsFit = false }).Action);

        var between = new QuickSynthesisBatch(5, 1, 10, T0);
        between.Next(Log(0));
        Assert.True(between.Clicked);
        Assert.Equal(QuickAction.CancelDialog, between.Next(Log(0.5) with { DialogOpen = true, MaterialsFit = false }).Action);
        Assert.Equal(QuickAction.NotStarted, between.Next(Log(1) with { MaterialsFit = false }).Action);
    }

    [Fact]
    public void A_count_dialog_that_never_opens_crafts_normally()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        batch.Next(Log(0));
        Assert.Equal(QuickAction.Wait, batch.Next(Log(4)).Action);
        Assert.Equal(QuickAction.NotStarted, batch.Next(Log(6)).Action);
    }

    [Fact]
    public void Nothing_is_sent_while_the_scene_is_busy_and_a_long_busy_scene_crafts_normally()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        Assert.Equal(QuickAction.Wait, batch.Next(Log(0) with { Busy = true }).Action);
        Assert.Equal(QuickAction.ClickQuickSynthesis, batch.Next(Log(1)).Action);
        Assert.Equal(QuickAction.Wait, batch.Next(Log(2) with { DialogOpen = true, Busy = true }).Action);
        Assert.Equal(QuickAction.Confirm, batch.Next(Log(3) with { DialogOpen = true }).Action);

        var stuck = new QuickSynthesisBatch(5, 1, 10, T0);
        stuck.Next(Log(0) with { Busy = true });
        Assert.Equal(QuickAction.NotStarted, stuck.Next(Log(11) with { Busy = true }).Action);
    }

    [Fact]
    public void A_stop_before_the_count_goes_in_cancels_the_dialog_and_starts_nothing()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        batch.Next(Log(0));
        Assert.Equal(QuickAction.CancelDialog, batch.Next(Log(1) with { DialogOpen = true, Stop = true }).Action);
        Assert.Equal(QuickAction.NotStarted, batch.Next(Log(1.5) with { Stop = true }).Action);
    }

    [Fact]
    public void A_stop_mid_batch_quits_once_and_counts_what_the_bags_got()
    {
        var batch = new QuickSynthesisBatch(10, 1, 10, T0);
        batch.Next(Log(0));
        batch.Next(Log(1) with { DialogOpen = true });
        batch.Next(Log(2) with { WindowOpen = true, Made = 0, Size = 10 });
        Assert.Equal(QuickAction.Quit, batch.Next(Log(5) with { WindowOpen = true, Made = 2, Size = 10, Bag = 12, Stop = true }).Action);
        batch.QuitLanded();
        Assert.Equal(QuickAction.Wait, batch.Next(Log(6) with { WindowOpen = true, Made = 3, Size = 10, Bag = 13, Stop = true }).Action);
        batch.Next(Log(7) with { Bag = 13, Stop = true });
        var done = batch.Next(Log(8) with { Bag = 13, Stop = true });
        Assert.Equal(QuickAction.Done, done.Action);
        Assert.Equal(3, done.Count);
    }

    [Fact]
    public void Quit_waits_for_a_free_scene()
    {
        var batch = new QuickSynthesisBatch(10, 1, 10, T0);
        batch.Next(Log(0));
        batch.Next(Log(1) with { DialogOpen = true });
        batch.Next(Log(2) with { WindowOpen = true, Made = 0, Size = 10 });
        Assert.Equal(QuickAction.Wait, batch.Next(Log(3) with { WindowOpen = true, Made = 1, Size = 10, Bag = 11, Stop = true, Busy = true }).Action);
        Assert.Equal(QuickAction.Quit, batch.Next(Log(4) with { WindowOpen = true, Made = 1, Size = 10, Bag = 11, Stop = true }).Action);
        Assert.True(batch.Started);
    }

    [Fact]
    public void Bags_that_disagree_with_the_window_ask_for_a_look_with_what_they_got()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        batch.Next(Log(0));
        batch.Next(Log(1) with { DialogOpen = true });
        batch.Next(Log(2) with { WindowOpen = true, Made = 0, Size = 5 });
        batch.Next(Log(9) with { WindowOpen = true, Made = 5, Size = 5, Bag = 13 });
        Assert.Equal(QuickAction.Wait, batch.Next(Log(10) with { Bag = 13 }).Action);
        var doubt = batch.Next(Log(20) with { Bag = 13 });
        Assert.Equal(QuickAction.Doubt, doubt.Action);
        Assert.Equal(3, doubt.Count);
    }

    [Fact]
    public void A_batch_that_stops_making_items_is_quit_and_asks_for_a_look()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        batch.Next(Log(0));
        batch.Next(Log(1) with { DialogOpen = true });
        batch.Next(Log(2) with { WindowOpen = true, Made = 1, Size = 5, Bag = 11 });
        Assert.Equal(QuickAction.Wait, batch.Next(Log(40) with { WindowOpen = true, Made = 1, Size = 5, Bag = 11 }).Action);
        Assert.Equal(QuickAction.Quit, batch.Next(Log(50) with { WindowOpen = true, Made = 1, Size = 5, Bag = 11 }).Action);
        batch.Next(Log(51) with { Bag = 11 });
        var doubt = batch.Next(Log(60) with { Bag = 11 });
        Assert.Equal(QuickAction.Doubt, doubt.Action);
        Assert.Equal(1, doubt.Count);
    }

    [Fact]
    public void A_window_that_never_opens_after_the_count_starts_nothing_when_the_bags_are_unchanged()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        batch.Next(Log(0));
        batch.Next(Log(1) with { DialogOpen = true });
        Assert.Equal(QuickAction.Wait, batch.Next(Log(5)).Action);
        Assert.Equal(QuickAction.NotStarted, batch.Next(Log(12)).Action);
    }

    [Fact]
    public void A_finished_window_that_will_not_close_asks_for_a_look_after_retrying()
    {
        var batch = new QuickSynthesisBatch(2, 1, 10, T0);
        batch.Next(Log(0));
        batch.Next(Log(1) with { DialogOpen = true });
        var open = Log(2) with { WindowOpen = true, Made = 2, Size = 2, Bag = 12 };
        Assert.Equal(QuickAction.Close, batch.Next(open).Action);
        Assert.Equal(QuickAction.Wait, batch.Next(open with { Now = T0.AddSeconds(2.5) }).Action);
        Assert.Equal(QuickAction.Close, batch.Next(open with { Now = T0.AddSeconds(3.5) }).Action);
        var doubt = batch.Next(open with { Now = T0.AddSeconds(13) });
        Assert.Equal(QuickAction.Doubt, doubt.Action);
        Assert.Equal(2, doubt.Count);
    }

    [Fact]
    public void A_dialog_that_will_not_cancel_is_retried_once_a_second_and_asks_for_a_look_after_five_seconds()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        batch.Next(Log(0));
        var open = Log(1) with { DialogOpen = true, Stop = true };
        Assert.Equal(QuickAction.CancelDialog, batch.Next(open).Action);
        Assert.Equal(QuickAction.Wait, batch.Next(open with { Now = T0.AddSeconds(1.5) }).Action);
        Assert.Equal(QuickAction.CancelDialog, batch.Next(open with { Now = T0.AddSeconds(2.1) }).Action);
        Assert.Equal(QuickAction.Doubt, batch.Next(open with { Now = T0.AddSeconds(6.5) }).Action);
    }

    [Fact]
    public void Materials_gone_without_a_window_ask_for_a_look_rather_than_a_normal_craft()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        batch.Next(Log(0));
        batch.Next(Log(1) with { DialogOpen = true });
        batch.Next(Log(12) with { MaterialsUsed = true });
        Assert.Equal(QuickAction.Doubt, batch.Next(Log(20) with { MaterialsUsed = true }).Action);
    }

    [Fact]
    public void HQ_materials_going_in_quit_the_batch_and_ask_for_a_look()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        batch.Next(Log(0));
        batch.Next(Log(1) with { DialogOpen = true });
        batch.Next(Log(2) with { WindowOpen = true, Made = 0, Size = 5 });
        Assert.Equal(QuickAction.Quit, batch.Next(Log(4) with { WindowOpen = true, Made = 1, Size = 5, Bag = 11, HqMaterialsUsed = true }).Action);
        batch.Next(Log(5) with { Bag = 11 });
        var doubt = batch.Next(Log(7) with { Bag = 11 });
        Assert.Equal(QuickAction.Doubt, doubt.Action);
        Assert.Equal(1, doubt.Count);
    }

    [Fact]
    public void A_quit_click_that_did_not_land_is_tried_again_each_second()
    {
        var batch = new QuickSynthesisBatch(10, 1, 10, T0);
        batch.Next(Log(0));
        batch.Next(Log(1) with { DialogOpen = true });
        var running = Log(2) with { WindowOpen = true, Made = 1, Size = 10, Bag = 11, Stop = true };
        Assert.Equal(QuickAction.Quit, batch.Next(running).Action);
        Assert.Equal(QuickAction.Wait, batch.Next(running with { Now = T0.AddSeconds(2.5) }).Action);
        Assert.Equal(QuickAction.Quit, batch.Next(running with { Now = T0.AddSeconds(3.1) }).Action);
        batch.QuitLanded();
        Assert.Equal(QuickAction.Wait, batch.Next(running with { Now = T0.AddSeconds(4.5) }).Action);
    }

    [Fact]
    public void A_quick_synthesis_window_already_open_starts_nothing_and_asks_for_a_look()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        var step = batch.Next(Log(0) with { WindowOpen = true, Made = 3, Size = 3 });
        Assert.Equal(QuickAction.Doubt, step.Action);
        Assert.Equal(0, step.Count);
    }

    [Fact]
    public void A_window_counter_for_another_batch_size_is_not_taken_as_finished()
    {
        var batch = new QuickSynthesisBatch(5, 1, 10, T0);
        batch.Next(Log(0));
        batch.Next(Log(1) with { DialogOpen = true });
        Assert.Equal(QuickAction.Wait, batch.Next(Log(2) with { WindowOpen = true, Made = 1, Size = 1, Bag = 11 }).Action);
    }
}
