using Provenance.Modules.GrandCompany.Logic;
using Xunit;

namespace Provenance.Tests;

public class CompanyHandoverTests
{
    [Fact]
    public void Selects_the_exact_visible_request_after_an_earlier_job_has_been_handed_in()
    {
        Assert.Equal(1, CompanyHandover.DisplayedRow([(500u, 1), (202u, 3)], 202, 3));
        Assert.Equal(-1, CompanyHandover.DisplayedRow([(202u, 1), (500u, 3)], 202, 3));
        Assert.Equal(-1, CompanyHandover.DisplayedRow([(202u, 3), (202u, 3)], 202, 3));
    }

    [Fact]
    public void A_seal_bonus_can_fill_the_last_space_but_must_not_waste_a_seal()
    {
        var request = new CompanyRequest(8, 500, 1, false, 203, 0);
        Assert.Equal(SealCheck.Fits, CompanyHandover.CheckSeals(request, false, 203, 15, 233).Check);
        Assert.Equal(SealCheck.Full, CompanyHandover.CheckSeals(request, false, 203, 15, 232).Check);
        request = request with { Seals = 200 };
        Assert.Equal(SealCheck.Fits, CompanyHandover.CheckSeals(request, true, 400, 10, 440).Check);
        Assert.Equal(SealCheck.Full, CompanyHandover.CheckSeals(request, true, 400, 10, 439).Check);
        Assert.Equal(SealCheck.Fits, CompanyHandover.CheckSeals(request, true, 440, 10, 440).Check);
        Assert.Equal(SealCheck.Unknown, CompanyHandover.CheckSeals(request, false, 0, 0, 1000).Check);
        Assert.Equal(SealCheck.Unknown, CompanyHandover.CheckSeals(request, false, 200, 0, null).Check);
        Assert.Equal(SealCheck.Unknown, CompanyHandover.CheckSeals(request, false, 350, 10, 1000).Check);
    }

    [Theory]
    [InlineData(225, 225, false, 0)]
    [InlineData(226, 225, true, 1)]
    [InlineData(226, 226, false, 0)]
    [InlineData(205, 224, true, 2)]
    [InlineData(205, 225, false, 0)] // The officer gives the final answer at this one-seal boundary.
    [InlineData(205, 226, false, 0)]
    public void A_fractional_allowance_uses_the_final_reward_shown(int shown, uint room, bool full, uint spend)
    {
        var offer = CompanyHandover.CheckSeals(new(8, 500, 1, false, 205, 0), false, shown, 10, room);
        Assert.Equal(full ? SealCheck.Full : SealCheck.Fits, offer.Check);
        Assert.Equal(spend, offer.SealsToSpend ?? 0);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    public void Old_high_quality_provisions_fit_at_the_normal_reward(uint job)
        => Assert.Equal(SealCheck.Fits, CompanyHandover.CheckSeals(new(job, 500, 1, false, 200, 0), true, 200, 0, 200).Check);

    [Fact]
    public void A_starred_HQ_craft_reports_the_exact_shortfall_when_only_the_base_seals_are_shown()
    {
        var request = new CompanyRequest(8, 500, 1, true, 200, 0);
        var offer = CompanyHandover.CheckSeals(request, true, 100, 10, 430);
        Assert.Equal(SealCheck.Full, offer.Check);
        Assert.Equal(10u, offer.SealsToSpend);
    }

    [Fact]
    public void A_replaced_offer_must_still_match_the_item_quality_and_safe_source()
    {
        var requested = new CompanyRequest(8, 500, 3, false, 100, 0);
        var offered = new CompanyOffer(500, 3, true, true);
        Assert.True(offered.Matches(requested, true));
        Assert.False((offered with { ItemId = 501 }).Matches(requested, true));
        Assert.False((offered with { Quantity = 2 }).Matches(requested, true));
        Assert.False((offered with { HighQuality = false }).Matches(requested, true));
        Assert.False((offered with { SafeSource = false }).Matches(requested, true));
    }

    [Fact]
    public void Only_a_single_stack_can_fill_the_officers_one_request_slot()
    {
        var stock = new CompanyStock().Add(4, false).Add(3, false).Add(2, true);
        Assert.Equal(7, stock.NormalQuality);
        Assert.Equal(2, stock.HighQuality);
        Assert.Equal(4, stock.LargestStack);
        Assert.Equal(4, stock.LargestNormalStack);
        Assert.Equal(2, stock.LargestHighStack);
    }
}
