using Provenance.Core.Logic.Scrips;
using Xunit;

namespace Provenance.Tests;

public class AppraiserShopsTests
{
    private const uint Appraisers = 3866626, NoNpcLeadsHere = 3866627;

    [Fact]
    public void The_first_scrip_shop_found_is_the_one_indexed()
        => Assert.True(AppraiserShops.Indexed(Appraisers, 0));

    [Fact]
    public void A_later_scrip_shop_no_appraiser_opens_is_left_out()
    {
        Assert.True(AppraiserShops.Indexed(Appraisers, Appraisers));
        Assert.False(AppraiserShops.Indexed(NoNpcLeadsHere, Appraisers));
    }
}
