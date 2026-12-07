using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class SteadyHandBalanceTests
{
    private const ulong Me = 7, Alt = 8;
    private const uint Mission = 540, Other = 541;
    private static readonly DateTime T0 = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private static SteadyHandBalance OnMission(int live = -1)
    {
        var b = new SteadyHandBalance();
        b.Observe(Me, Mission, live, T0);
        return b;
    }

    [Fact]
    public void An_unreadable_slot_with_no_observation_gives_the_allowance_less_the_confirmed_uses()
    {
        var b = OnMission();
        Assert.Null(b.Known);
        Assert.Equal(4, b.Left(4));
        b.Spent();
        Assert.Equal(3, b.Left(4));
    }

    [Fact]
    public void A_readable_slot_gives_the_live_count()
    {
        var b = OnMission(live: 2);
        Assert.Equal(2, b.Known);
        Assert.Equal(2, b.Left(4));
    }

    [Fact]
    public void One_confirmed_use_then_an_unreadable_slot_gives_the_balance_less_one_not_the_allowance_again()
    {
        var b = OnMission(live: 3);
        b.Spent();
        b.Observe(Me, Mission, -1, T0.AddSeconds(1));
        Assert.Equal(2, b.Left(4));
    }

    [Fact]
    public void A_readable_higher_count_after_an_unreadable_one_is_a_refill()
    {
        var b = OnMission(live: 1);
        b.Spent();
        b.Observe(Me, Mission, -1, T0.AddSeconds(1));
        Assert.Equal(0, b.Left(4));
        b.Observe(Me, Mission, 4, T0.AddSeconds(2));
        Assert.Equal(4, b.Left(4));
    }

    [Fact]
    public void Another_mission_starts_afresh()
    {
        var b = OnMission(live: 1);
        b.Spent();
        b.Observe(Me, Other, -1, T0.AddSeconds(1));
        Assert.Null(b.Known);
        Assert.Equal(4, b.Left(4));
    }

    [Fact]
    public void A_restart_of_the_same_mission_seen_through_no_mission_starts_from_the_allowance()
    {
        var b = OnMission(live: 2);
        b.Spent();
        b.Spent();
        // The preview is closed: only the core's frame observer sees the mission end and the same one taken again.
        b.Observe(Me, 0, -1, T0.AddSeconds(1));
        b.Observe(Me, Mission, -1, T0.AddSeconds(2));
        Assert.Equal(4, b.Left(4));
    }

    [Fact]
    public void Another_character_starts_afresh()
    {
        var b = OnMission(live: 1);
        b.Spent();
        b.Observe(Alt, Mission, -1, T0.AddSeconds(1));
        Assert.Equal(4, b.Left(4));
    }

    [Fact]
    public void Moments_the_mission_cannot_be_read_keep_the_estimate()
    {
        var b = OnMission(live: 3);
        b.Spent();
        b.Observe(Me, null, -1, T0.AddSeconds(1));
        b.Observe(0, null, -1, T0.AddSeconds(3));
        b.Observe(Me, Mission, -1, T0.AddSeconds(4));
        Assert.Equal(2, b.Left(4));
    }

    [Fact]
    public void A_long_spell_without_the_mission_read_is_a_gap_and_the_allowance_is_used_until_the_slot_is_read()
    {
        var b = OnMission(live: 1);
        b.Spent();
        b.Observe(Me, null, -1, T0.AddSeconds(1));
        b.Observe(Me, null, -1, T0.AddSeconds(1) + SteadyHandBalance.Gap + TimeSpan.FromSeconds(1));
        b.Observe(Me, Mission, -1, T0.AddMinutes(5));
        Assert.Equal(4, b.Left(4));
        b.Observe(Me, Mission, 1, T0.AddMinutes(5).AddSeconds(1));
        Assert.Equal(1, b.Left(4));
    }

    [Fact]
    public void A_spend_on_the_Crafter_page_is_seen_by_the_preview_and_by_the_Cosmic_loop_on_the_same_mission()
    {
        var shared = OnMission(live: 4);
        Assert.Equal(4, shared.Left(4)); // the preview before the run
        shared.Spent();                   // a confirmed use during the run
        shared.Observe(Me, Mission, -1, T0.AddSeconds(1));
        Assert.Equal(3, shared.Left(4)); // the preview, the slot unreadable on return
        Assert.Equal(3, shared.Left(4)); // the Cosmic loop adopting the mission, not the row's 4
    }

    [Fact]
    public void A_spend_with_no_mission_seen_counts_for_nothing()
    {
        var b = new SteadyHandBalance();
        b.Spent();
        b.Observe(Me, Mission, -1, T0);
        Assert.Equal(4, b.Left(4));
    }

    [Theory]
    // granted, spent this run, live charges (Crafter page), known balance, uses this attempt, expected
    [InlineData(4, 0, true, null, 0, 4)]
    [InlineData(4, 1, true, null, 1, 3)]
    [InlineData(4, 1, true, 2, 1, 2)]
    [InlineData(4, 1, true, 9, 1, 4)]
    [InlineData(3, 1, false, null, 2, 2)]
    [InlineData(3, 1, false, 1, 2, 1)]
    [InlineData(3, 3, false, 2, 3, 0)]
    [InlineData(0, 0, true, 4, 0, 0)]
    public void A_craft_plans_with_what_its_mission_still_lends(int granted, int spent, bool live, int? known, int uses, int expected)
        => Assert.Equal(expected, CosmicCraftActions.Left(granted, spent, live, known, uses));

    [Theory]
    [InlineData(0, 3, true)]
    [InlineData(-1, 0, true)]
    [InlineData(-1, 2, false)]
    [InlineData(1, 0, false)]
    public void An_unreadable_slot_does_not_block_Steady_Hand_while_the_balance_has_charges(int live, int balance, bool blocked)
        => Assert.Equal(blocked, CosmicCraftActions.SteadyHandOut(live, balance));
}
