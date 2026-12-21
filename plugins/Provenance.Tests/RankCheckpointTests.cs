using System;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class RankCheckpointTests
{
    private static readonly DateTime Now = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
    private static readonly RankReading Before = new(123, 700, 3, 90, 100, 8);

    [Fact]
    public void A_cancelled_trip_resumes_travel_after_a_pause_or_fight_with_the_original_deadline()
    {
        var trip = new RankTrip(Now);
        Assert.Equal(RankTravel.Start, trip.Next(Now, idle: true, ready: true));
        Assert.Equal(RankTravel.Wait, trip.Next(Now, idle: true, ready: false));
        Assert.Equal(RankTravel.Tick, trip.Next(Now.AddSeconds(3), idle: false, ready: false));
        Assert.Equal(RankTravel.Start, trip.Next(Now.AddMinutes(2), idle: true, ready: true));
        Assert.Equal(RankTravel.Expired, trip.Next(Now.AddMinutes(5), idle: true, ready: true));
    }

    [Fact]
    public void The_journal_and_bar_can_update_in_either_order()
    {
        var watch = new RankCheckpoint(Before, Now);
        Assert.Equal(RankAction.Wait, watch.Read(Before, false, Now));
        var filled = Before with { Value = 100 };
        Assert.Equal(RankAction.Wait, watch.Read(filled, true, Now));
        Assert.Equal(RankAction.Offer, watch.Read(filled, false, Now.AddSeconds(1)));
        Assert.Equal(RankAction.Continue, watch.Read(Before with { Value = 95 }, false, Now.AddSeconds(1)));
        Assert.Equal(RankAction.Continue, watch.Read(filled with { Rank = 4, Value = 0 }, false, Now.AddSeconds(1)));
    }

    [Fact]
    public void A_full_bar_after_declining_does_not_trigger_another_pause()
    {
        Assert.True(Before.Watch(true, TribeGoal.RankUp, 10, true));
        Assert.False(Before.Watch(false, TribeGoal.RankUp, 10, true));
        Assert.False(Before.Watch(true, TribeGoal.Currency, 10, true));
        Assert.False(Before.Watch(true, TribeGoal.RankUp, 10, false));
        Assert.False((Before with { Value = 100 }).Watch(true, TribeGoal.RankUp, 10, true));
        Assert.False((Before with { Rank = 8 }).Watch(true, TribeGoal.RankUp, 10, true));
    }

    [Fact]
    public void Uncertain_updates_need_review_and_changed_characters_or_days_invalidate_the_batch()
    {
        var watch = new RankCheckpoint(Before, Now);
        Assert.Equal(RankAction.Review, watch.Read(Before, false, Now.AddSeconds(8)));
        Assert.Equal(RankAction.Review, watch.Read(Before with { Value = 100 }, true, Now.AddSeconds(9)));
        Assert.Equal(RankAction.Restart, watch.Read(Before with { Character = 124 }, false, Now));
        Assert.Equal(RankAction.Restart, watch.Read(Before with { Day = 701 }, false, Now));
        Assert.False(Before.SameDay(0, 700));
    }

    [Fact]
    public void The_daily_reset_waits_for_the_craft_or_gathering_under_way_but_another_character_does_not()
    {
        Assert.True(Before.MayGoOn(123, 700, making: false));
        Assert.True(Before.MayGoOn(123, 701, making: true));
        Assert.False(Before.MayGoOn(123, 701, making: false));
        Assert.False(Before.MayGoOn(124, 700, making: true));
        Assert.False(Before.MayGoOn(0, 700, making: true));
    }
}
