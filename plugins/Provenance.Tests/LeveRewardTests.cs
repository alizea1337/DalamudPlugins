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
