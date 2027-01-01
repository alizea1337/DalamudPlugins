using Provenance.Core.Logic.Inventory;
using Xunit;

namespace Provenance.Tests;

public sealed class BagPageTests
{
    private static readonly BagPage Ready = new(true, true, 35);
    private static readonly BagPage Loading = new(true, false, 35);

    [Theory]
    [InlineData(false, true, 35)]
    [InlineData(true, false, 35)]
    [InlineData(true, true, -1)]
    [InlineData(true, true, 0)]
    [InlineData(true, true, 34)]
    [InlineData(true, true, 36)]
    public void Never_call_a_slot_reader_before_the_whole_page_has_storage(bool loaded, bool storage, int size)
    {
        var page = new BagPage(loaded, storage, size);
        Assert.False(page.Complete(_ => throw new System.InvalidOperationException("unsafe read")));
    }

    [Fact]
    public void The_last_slot_can_invalidate_the_page()
    {
        Assert.False(Ready.Complete(i => i != 34));
        var visited = 0;
        Assert.True(Ready.Complete(i => i == visited++));
        Assert.Equal(35, visited);
    }

    [Fact]
    public void Only_count_complete_saddlebag_pairs_and_keep_premium_optional()
    {
        Assert.Equal(0, BagPage.SaddlebagPages(default, default, default, default));
        Assert.Equal(2, BagPage.SaddlebagPages(Ready, Ready, default, default));
        Assert.Equal(4, BagPage.SaddlebagPages(Ready, Ready, Ready, Ready));
        Assert.Null(BagPage.SaddlebagPages(Ready, default, default, default));
        Assert.Null(BagPage.SaddlebagPages(default, Ready, default, default));
        Assert.Null(BagPage.SaddlebagPages(Ready, Loading, default, default));
        Assert.Null(BagPage.SaddlebagPages(Ready, Ready, Ready, Loading));
        Assert.Null(BagPage.SaddlebagPages(Ready, Ready, default, Ready));
        Assert.Null(BagPage.SaddlebagPages(default, default, Ready, Ready));
    }
}
