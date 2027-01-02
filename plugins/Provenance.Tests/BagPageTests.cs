using Provenance.Core.Logic.Inventory;
using Xunit;

namespace Provenance.Tests;

public sealed class BagPageTests
{
    private static readonly BagPage Ready = new(true, true, 35);
    private static readonly BagPage Loading = new(true, false, 35);

    [Theory]
    [InlineData(14)]
    [InlineData(18)]
    [InlineData(25)]
    [InlineData(35)]
    [InlineData(50)]
    public void A_physical_page_has_exactly_the_expected_number_of_slots(int slots)
    {
        Assert.True(new BagPage(true, true, slots).HasSlots(slots));
        Assert.False(new BagPage(true, true, slots - 1).HasSlots(slots));
        Assert.False(new BagPage(true, true, slots + 1).HasSlots(slots));
        Assert.False(new BagPage(false, true, slots).HasSlots(slots));
        Assert.False(new BagPage(true, false, slots).HasSlots(slots));
    }

    [Theory]
    [InlineData(null, false, false, null, null)]
    [InlineData(0, false, false, 0, null)]
    [InlineData(2, false, false, null, 0)]
    [InlineData(4, false, null, null, 0)]
    [InlineData(0, true, false, null, null)]
    [InlineData(2, true, false, 2, null)]
    [InlineData(4, true, false, null, 2)]
    [InlineData(null, true, true, null, null)]
    [InlineData(2, true, true, null, null)]
    [InlineData(4, true, true, 4, null)]
    [InlineData(0, true, null, null, null)]
    [InlineData(2, true, null, 2, null)]
    [InlineData(4, true, null, 4, null)]
    [InlineData(2, null, null, 2, null)]
    public void Only_compare_identical_pages_or_identify_where_new_stock_begins(
        int? loaded, bool? included, bool? premium, int? comparable, int? additionalFrom)
    {
        var view = BagPage.Compare(loaded, included, premium);
        Assert.Equal(comparable, view.Comparable);
        Assert.Equal(additionalFrom, view.AdditionalFrom);
    }

    [Fact]
    public void A_transfer_needs_the_same_complete_pages_before_and_after_the_purchase()
    {
        foreach (var before in new[] { 0, 2, 4 })
            foreach (var loaded in new int?[] { null, 0, 2, 4 })
                Assert.Equal(before == loaded, BagPage.KnownStorage(loaded, before));
        // Never opened since the login counts as known for as long as it stays that way: nothing can come out of it.
        Assert.True(BagPage.KnownStorage(0, 0));
        Assert.False(BagPage.KnownStorage(2, 0));
        Assert.False(BagPage.KnownStorage(0, 2));
        Assert.False(BagPage.KnownStorage(null, 0));
        // Unreadable when the purchase began: nothing later agrees with it, a saddlebag that turns out unopened included.
        foreach (var loaded in new int?[] { null, 0, 2, 4 }) Assert.False(BagPage.KnownStorage(loaded, -1));
    }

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

    /// <summary>Waiting helps with bags that are loading, not with a saddlebag the player has to open.</summary>
    [Theory]
    // An order that counted the saddlebag, and its pages went away, all of them or the premium pair.
    [InlineData(true, false, 2, 0, true)]
    [InlineData(true, true, 2, 0, true)]
    [InlineData(true, true, 4, 2, true)]
    // Half loaded: it matters to an order that compares its pages, and to a plan that counts the saddlebag.
    [InlineData(true, true, null, null, true)]
    [InlineData(true, false, 2, null, true)]
    [InlineData(true, false, 0, null, true)]
    [InlineData(true, false, null, null, false)]
    // The bags themselves are still loading: that comes first.
    [InlineData(false, true, 2, 0, false)]
    [InlineData(false, true, null, null, false)]
    // All there, more than the order counted so far, or never opened and never counted.
    [InlineData(true, true, 2, 2, false)]
    [InlineData(true, true, 0, 2, false)]
    [InlineData(true, true, null, 0, false)]
    [InlineData(true, true, 0, 0, false)]
    public void The_saddlebag_is_named_only_when_it_is_what_is_missing(bool bagsReady, bool counted, int? required, int? loaded, bool missing)
        => Assert.Equal(missing, BagPage.MissesSaddlebag(bagsReady, counted, required, loaded));

    /// <summary>The game may flag both premium pages as loaded for a player who doesn't have them: no slots on either.</summary>
    [Fact]
    public void A_premium_pair_without_slots_counts_as_not_there()
    {
        foreach (var storage in new[] { true, false })
        {
            var none = new BagPage(true, storage, 0);
            Assert.Equal(2, BagPage.SaddlebagPages(Ready, Ready, none, none));
            Assert.Equal(0, BagPage.SaddlebagPages(default, default, none, none));
            // Everything else about the pairs still holds: no half pair, and the normal pages can't be left out.
            Assert.Null(BagPage.SaddlebagPages(Ready, Ready, Ready, none));
            Assert.Null(BagPage.SaddlebagPages(Ready, Ready, none, Ready));
            Assert.Null(BagPage.SaddlebagPages(Ready, Ready, none, default));
            Assert.Null(BagPage.SaddlebagPages(Ready, default, none, none));
            Assert.Null(BagPage.SaddlebagPages(Ready, Loading, none, none));
            Assert.Null(BagPage.SaddlebagPages(none, none, default, default));
            Assert.Null(BagPage.SaddlebagPages(none, none, none, none));
        }
        // An order that counted the premium pages waits for them: a pair without slots is no proof that they are empty.
        Assert.Null(BagPage.ForRun(2, true, true));
    }
}
