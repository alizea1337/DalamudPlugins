using System;
using Provenance.Modules.Levequests.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LeveRewardTests
{
    private const string Leve = "A Clockwork Wonder";
    private static readonly string[] OurWindow = ["Levequest Complete", "A Clockwork Wonder", "Gil"];

    [Fact]
    public void Our_window_with_no_choice_gets_one_press()
        => Assert.Equal(RewardMove.Press, LeveReward.Decide(OurWindow, Leve, choices: 0, canComplete: true, pressed: false, receiptLate: false));

    [Fact]
    public void The_name_matches_as_the_window_shows_it()
        => Assert.True(LeveReward.Ours(["  a clockwork wonder "], Leve));

    [Fact]
    public void A_soft_hyphen_on_one_side_only_still_matches()
    {
        Assert.True(LeveReward.Ours(["A Clock\u00ADwork Wonder"], Leve));
        Assert.True(LeveReward.Ours(OurWindow, "A Clock\u00ADwork Wonder"));
    }

    [Fact]
    public void Another_window_is_left_to_the_player()
        => Assert.Equal(RewardMove.Player, LeveReward.Decide(["Levequest Complete", "Other Leve"], Leve, 0, true, false, false));

    [Fact]
    public void An_empty_leve_name_never_matches()
        => Assert.False(LeveReward.Ours(OurWindow, " "));

    [Fact]
    public void A_choice_of_rewards_is_left_to_the_player()
        => Assert.Equal(RewardMove.Player, LeveReward.Decide(OurWindow, Leve, choices: 2, canComplete: true, pressed: false, receiptLate: false));

    [Fact]
    public void A_button_not_yet_enabled_is_waited_for()
        => Assert.Equal(RewardMove.Wait, LeveReward.Decide(OurWindow, Leve, 0, canComplete: false, pressed: false, receiptLate: false));

    [Fact]
    public void After_the_press_it_waits_for_the_receipt_and_never_presses_again()
        => Assert.Equal(RewardMove.Wait, LeveReward.Decide(OurWindow, Leve, 0, canComplete: true, pressed: true, receiptLate: false));

    [Fact]
    public void A_receipt_that_doesnt_come_is_left_to_the_player()
        => Assert.Equal(RewardMove.Player, LeveReward.Decide(OurWindow, Leve, 0, canComplete: true, pressed: true, receiptLate: true));
}

public sealed class RewardSettleTests
{
    private static readonly DateTime T0 = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_first_frame_is_not_settled_yet()
        => Assert.Equal(SettleState.Waiting, new RewardSettle().Observe(["Leve", "Gil"], T0));

    [Fact]
    public void The_same_texts_on_the_next_frame_are_settled()
    {
        var settle = new RewardSettle();
        settle.Observe(["Leve", "Gil"], T0);
        Assert.Equal(SettleState.Settled, settle.Observe(["Gil", "Leve"], T0.AddMilliseconds(16)));
    }

    [Fact]
    public void Empty_texts_never_settle()
    {
        var settle = new RewardSettle();
        settle.Observe([], T0);
        Assert.Equal(SettleState.Waiting, settle.Observe([], T0.AddMilliseconds(16)));
    }

    [Fact]
    public void Texts_that_change_start_the_count_again()
    {
        var settle = new RewardSettle();
        settle.Observe(["Leve"], T0);
        Assert.Equal(SettleState.Waiting, settle.Observe(["Leve", "Gil"], T0.AddMilliseconds(16)));
        Assert.Equal(SettleState.Settled, settle.Observe(["Leve", "Gil"], T0.AddMilliseconds(32)));
    }

    [Fact]
    public void Texts_that_never_settle_time_out_after_two_seconds()
    {
        var settle = new RewardSettle();
        settle.Observe(["A"], T0);
        settle.Observe(["B"], T0.AddSeconds(1));
        Assert.Equal(SettleState.TimedOut, settle.Observe(["C"], T0.AddSeconds(2)));
    }

    [Fact]
    public void Once_settled_it_stays_settled()
    {
        var settle = new RewardSettle();
        settle.Observe(["Leve"], T0);
        settle.Observe(["Leve"], T0.AddMilliseconds(16));
        Assert.Equal(SettleState.Settled, settle.Observe(["Other"], T0.AddSeconds(5)));
    }

    [Fact]
    public void A_reset_starts_over()
    {
        var settle = new RewardSettle();
        settle.Observe(["Leve"], T0);
        settle.Observe(["Leve"], T0.AddMilliseconds(16));
        settle.Reset();
        Assert.Equal(SettleState.Waiting, settle.Observe(["Leve"], T0.AddSeconds(5)));
    }
}
