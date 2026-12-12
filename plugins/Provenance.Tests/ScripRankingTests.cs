using System.Linq;
using Provenance.Core.Logic.Scrips;
using Xunit;

namespace Provenance.Tests;

/// <summary>Scrip tasks rank by scrips per minute of making or gathering; no estimate means after the ranked ones, in the old order.</summary>
public class ScripRankingTests
{
    private record Item(string Name, double? Seconds, int Scrips);

    private static string[] Rank(params Item[] items)
        => ScripRanking.ByScripsPerMinute(items, i => i.Seconds, i => i.Scrips).Select(i => i.Name).ToArray();

    [Fact]
    public void Higher_scrips_per_minute_comes_first()
    {
        // B pays 1200 in 60 s, A 600 in 60 s, C 600 in 120 s.
        Assert.Equal(new[] { "B", "A", "C" }, Rank(new("A", 60, 600), new("C", 120, 600), new("B", 60, 1200)));
    }

    [Fact]
    public void Fewer_items_but_slower_loses_to_more_items_but_faster()
    {
        Assert.Equal(new[] { "Quick", "Slow" }, Rank(new("Slow", 600, 1000), new("Quick", 100, 500)));
    }

    [Fact]
    public void Equal_rates_keep_the_old_order()
    {
        Assert.Equal(new[] { "X", "Y", "Z" }, Rank(new("X", 60, 100), new("Y", 120, 200), new("Z", 30, 50)));
    }

    [Fact]
    public void Without_an_estimate_a_task_goes_after_the_ranked_ones_in_its_old_order()
    {
        Assert.Equal(new[] { "R1", "R2", "N1", "N2" },
            Rank(new("N1", null, 9999), new("R2", 300, 100), new("N2", null, 1), new("R1", 30, 100)));
    }

    [Fact]
    public void Zero_or_negative_time_counts_as_no_estimate_and_never_divides_by_zero()
    {
        Assert.Equal(new[] { "Ok", "Zero", "Negative" }, Rank(new("Zero", 0, 100), new("Ok", 60, 100), new("Negative", -5, 100)));
    }

    [Fact]
    public void Nothing_in_gives_nothing_out()
    {
        Assert.Empty(Rank());
    }
}
