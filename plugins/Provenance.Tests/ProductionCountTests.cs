using Provenance.Core.Logic.Production;
using Xunit;

namespace Provenance.Tests;

public sealed class ProductionCountTests
{
    private const uint Ingot = 5057, Rivet = 5100;

    [Fact]
    public void An_item_outside_the_list_counts_every_quality()
        => Assert.Equal(7, ProductionCount.Counted([new ProductionItem(Ingot, false, 3)], Rivet, hqForNormal: false, normal: 4, hq: 3));

    [Fact]
    public void A_high_quality_only_item_counts_only_high_quality()
        => Assert.Equal(3, ProductionCount.Counted([new ProductionItem(Ingot, true, 3)], Ingot, hqForNormal: true, normal: 4, hq: 3));

    [Fact]
    public void A_normal_item_counts_normal_only_by_default()
        => Assert.Equal(4, ProductionCount.Counted([new ProductionItem(Ingot, false, 3)], Ingot, hqForNormal: false, normal: 4, hq: 3));

    [Fact]
    public void A_normal_item_counts_high_quality_too_with_the_setting_on()
        => Assert.Equal(7, ProductionCount.Counted([new ProductionItem(Ingot, false, 3)], Ingot, hqForNormal: true, normal: 4, hq: 3));

    [Fact]
    public void An_item_wanted_in_both_qualities_counts_both()
        => Assert.Equal(7, ProductionCount.Counted([new ProductionItem(Ingot, false, 1), new ProductionItem(Ingot, true, 1)], Ingot, false, 4, 3));

    [Theory]
    [InlineData(true, false, 2, 5, 5)]
    [InlineData(false, false, 2, 5, 2)]
    [InlineData(false, true, 2, 5, 7)]
    [InlineData(false, false, -3, 5, 0)]
    public void Gained_counts_the_quality_the_slot_takes(bool hqOnly, bool hqForNormal, int normal, int hq, int expected)
        => Assert.Equal(expected, ProductionCount.Gained(hqOnly, hqForNormal, normal, hq));

    [Theory]
    [InlineData(5, 2, 3)]
    [InlineData(1, 2, 0)]
    public void Spare_leaves_the_kept_copies(int have, int kept, int expected)
        => Assert.Equal(expected, ProductionCount.Spare(have, kept));

    [Fact]
    public void Each_kind_of_work_runs_at_most_twice_a_pass()
    {
        var rounds = new PassRounds<string>();
        Assert.True(rounds.Next("shop"));
        Assert.True(rounds.Next("shop"));
        Assert.True(rounds.Next("gather"));
        Assert.False(rounds.Next("shop"));
        rounds.Clear();
        Assert.True(rounds.Next("shop"));
    }
}
