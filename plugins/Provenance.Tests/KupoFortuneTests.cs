using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class KupoFortuneTests
{
    private static readonly RestorationSupply Supply = new(7, 31945, "Grade 4 Skybuilders' Bed", 8, 80, 255, 500, 700, 900, 17, 22, 30);

    [Fact]
    public void Stamp_qualification_and_scrip_room_use_the_actual_job_level_and_rating()
    {
        Assert.False(Supply.Eligible(79));
        Assert.True(Supply.Eligible(100));
        Assert.Equal(0, Supply.Reward(499));
        Assert.Equal(17, Supply.Reward(500));
        Assert.Equal(22, Supply.Reward(899));
        Assert.Equal(30, Supply.Reward(900));
        Assert.True(Supply.Fits(9970, 900));
        Assert.False(Supply.Fits(9971, 900));
    }

    [Fact]
    public void Only_one_new_qualified_bag_slot_may_be_handed_over()
    {
        var old = new KupoItem(1, 4, 880);
        var made = new KupoItem(1, 5, 880);
        Assert.Equal(made, KupoFortune.NewCraft([old], [made, old], 500));
        Assert.Null(KupoFortune.NewCraft([old], [old], 500));
        Assert.Null(KupoFortune.NewCraft([old], [made], 500));
        Assert.Null(KupoFortune.NewCraft([old], [old, made, new(1, 6, 880)], 500));
        Assert.Null(KupoFortune.NewCraft([old], [old, new(1, 5, 499)], 500));
        Assert.Null(KupoFortune.NewCraft([old], [old with { Rating = 501 }, made], 500));
    }

    [Theory]
    [InlineData(" 3 / 10 ", 3)]
    [InlineData("１０／１０", 10)]
    [InlineData("0/10", 0)]
    [InlineData("11/10", null)]
    [InlineData("5/10000", null)]
    [InlineData("105", null)]
    public void Voucher_balance_requires_the_games_card_limit(string counter, int? wanted)
        => Assert.Equal(wanted, KupoFortune.Vouchers(counter));

    [Fact]
    public void Hand_in_requires_the_original_inventory_and_the_matching_currency_credit()
    {
        var old = new KupoItem(3, 10, 500);
        var made = new KupoItem(1, 5, 580);
        Assert.True(KupoFortune.Received([old], [old], 42, 59, 17));
        Assert.False(KupoFortune.Received([old], [old, made], 42, 59, 17));
        Assert.False(KupoFortune.Received([old], [], 42, 59, 17));
        Assert.False(KupoFortune.Received([old], [old], 42, 86, 17));
    }

    [Fact]
    public void A_scratched_card_must_finish_on_the_chosen_seal_and_award_a_prize()
    {
        Assert.False(KupoFortune.DrawReceived(2, 0, 0, true));
        Assert.False(KupoFortune.DrawReceived(3, 1, 0, true));
        Assert.False(KupoFortune.DrawReceived(3, 1, 1, false));
        Assert.True(KupoFortune.DrawReceived(3, 1, 1, true));
    }

    [Fact]
    public void A_delayed_voucher_takes_precedence_over_a_craft_or_a_second_hand_in()
    {
        Assert.Equal(KupoSupplyStep.Redeem, KupoFortune.NextSupply(2, 3, true, false));
        Assert.Equal(KupoSupplyStep.Redeem, KupoFortune.NextSupply(2, 2, false, true));
        Assert.Equal(KupoSupplyStep.Offer, KupoFortune.NextSupply(2, 2, true, false));
        Assert.Equal(KupoSupplyStep.Craft, KupoFortune.NextSupply(2, 2, false, false));
        Assert.Equal(KupoSupplyStep.Changed, KupoFortune.NextSupply(2, 4, true, false));
        Assert.False(KupoFortune.PartialStamp(4, 5));
        Assert.False(KupoFortune.PartialStamp(null, 1));
        Assert.False(KupoFortune.PartialStamp(2, 2));
        Assert.True(KupoFortune.PartialStamp(2, 3));
    }
}
