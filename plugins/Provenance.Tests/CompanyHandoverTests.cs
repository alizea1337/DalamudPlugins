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
        Assert.Equal(SealCheck.Fits, CompanyHandover.CheckSeals(203, 8, false, 203, 15, 233));
        Assert.Equal(SealCheck.Full, CompanyHandover.CheckSeals(203, 15, false, 203, 15, 232));
        Assert.Equal(SealCheck.Fits, CompanyHandover.CheckSeals(200, 8, true, 400, 10, 440));
        Assert.Equal(SealCheck.Full, CompanyHandover.CheckSeals(200, 8, true, 400, 10, 439));
        Assert.Equal(SealCheck.Fits, CompanyHandover.CheckSeals(200, 8, true, 440, 10, 440));
        Assert.Equal(SealCheck.Unknown, CompanyHandover.CheckSeals(200, 8, false, 0, 0, 1000));
        Assert.Equal(SealCheck.Unknown, CompanyHandover.CheckSeals(200, 8, false, 200, 0, null));
        Assert.Equal(SealCheck.Unknown, CompanyHandover.CheckSeals(200, 8, false, 350, 10, 1000));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    public void Old_high_quality_provisions_fit_at_the_normal_reward(uint job)
        => Assert.Equal(SealCheck.Fits, CompanyHandover.CheckSeals(200, job, true, 200, 0, 200));

    [Fact]
    public void A_starred_HQ_craft_reports_the_exact_shortfall_when_only_the_base_seals_are_shown()
    {
        var request = new CompanyRequest(8, 500, 1, true, 200, 0);
        var offer = CompanyHandover.CheckSeals(request, true, 100, 10, 430);
        Assert.Equal(SealCheck.Full, offer.Check);
        Assert.Equal(10u, offer.SealsToSpend);
    }

    [Fact]
    public void Only_a_single_stack_can_fill_the_officers_one_request_slot()
    {
        var stock = new CompanyStock().Add(4, false).Add(3, false).Add(2, true);
        Assert.Equal(7, stock.NormalQuality);
        Assert.Equal(2, stock.HighQuality);
        Assert.Equal(4, stock.LargestStack);
    }
}
