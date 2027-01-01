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
    public void Only_the_pages_counted_at_the_start_may_contribute_to_order_gains()
    {
        Assert.Equal(0, BagPage.ForRun(4, false, false));
        Assert.Equal(2, BagPage.ForRun(4, true, false));
        Assert.Equal(4, BagPage.ForRun(4, true, true));
        Assert.Null(BagPage.ForRun(2, true, true));
        Assert.Null(BagPage.ForRun(0, true, false));
        Assert.Null(BagPage.ForRun(null, true, false));
        Assert.Null(BagPage.ForRun(null, null, null));
        Assert.Equal(0, BagPage.ForRun(0, null, null));
        Assert.Equal(2, BagPage.ForRun(2, null, null));
        Assert.Equal(4, BagPage.ForRun(4, null, null));
        // A legacy checkpoint did not record premium access. It still needs at least the normal pages.
        Assert.Null(BagPage.ForRun(0, true, null));
        Assert.Equal(2, BagPage.ForRun(2, true, null));
        Assert.Equal(4, BagPage.ForRun(4, true, null));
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
