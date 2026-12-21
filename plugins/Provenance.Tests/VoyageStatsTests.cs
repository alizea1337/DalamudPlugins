using System.Linq;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

public class VoyageStatsTests
{
    private const long Now = 1_766_300_000;
    private const long Day = 86_400;

    private static VoyageRecord Voyage(long ago, uint route, uint? points, int? caught = null, int[]? currents = null,
        VoyagePlayer? played = VoyagePlayer.Provenance)
        => new(Now - ago, route, [], [], points, null, [], caught, currents, [], played, null, null, null);

    [Fact]
    public void A_voyage_without_points_counts_as_a_voyage_but_not_in_the_average_or_the_best()
    {
        var summary = VoyageStats.Summarise([Voyage(100, 1, 10_000), Voyage(200, 1, null), Voyage(300, 2, 6_000)], Now, 0);
        Assert.Equal(3, summary.Voyages);
        Assert.Equal(8_000, summary.AveragePoints);
        Assert.Equal(10_000u, summary.BestPoints);
    }

    [Fact]
    public void Nothing_read_leaves_the_figures_unknown_rather_than_zero()
    {
        var summary = VoyageStats.Summarise([Voyage(100, 1, null, played: null)], Now, 0);
        Assert.Equal(1, summary.Voyages);
        Assert.Null(summary.AveragePoints);
        Assert.Null(summary.BestPoints);
        Assert.Null(summary.CatchesPerVoyage);
        Assert.Null(summary.SpectralRate);
        Assert.Equal(0, VoyageStats.Summarise([], Now, 0).Voyages);
    }

    [Fact]
    public void The_period_keeps_only_voyages_within_its_days()
    {
        var kept = new[] { Voyage(Day, 1, 1_000), Voyage(6 * Day, 1, 2_000), Voyage(8 * Day, 1, 3_000), Voyage(40 * Day, 1, 4_000) };
        Assert.Equal(2, VoyageStats.Summarise(kept, Now, 7).Voyages);
        Assert.Equal(3, VoyageStats.Summarise(kept, Now, 30).Voyages);
        Assert.Equal(4, VoyageStats.Summarise(kept, Now, 0).Voyages);
        Assert.Equal(1_500, VoyageStats.Summarise(kept, Now, 7).AveragePoints);
    }

    [Fact]
    public void Catches_and_the_spectral_rate_are_taken_over_the_voyages_that_read_them()
    {
        var summary = VoyageStats.Summarise(
        [
            Voyage(100, 1, 9_000, caught: 50, currents: [1, 0, 1]),
            Voyage(200, 1, 9_000, caught: 40, currents: [0, 0, 1]),
            Voyage(300, 1, 9_000),
        ], Now, 0);
        Assert.Equal(45, summary.CatchesPerVoyage);
        // Three of six watched stops had a current.
        Assert.Equal(0.5, summary.SpectralRate);
    }

    [Fact]
    public void Points_by_route_give_each_route_its_voyages_and_average_most_sailed_first()
    {
        var summary = VoyageStats.Summarise([Voyage(100, 7, 10_000), Voyage(200, 3, 4_000), Voyage(300, 7, 12_000), Voyage(400, 7, null)], Now, 0);
        Assert.Equal(new uint[] { 7, 3 }, summary.Routes.Select(r => r.Route));
        Assert.Equal(3, summary.Routes[0].Voyages);
        Assert.Equal(11_000, summary.Routes[0].AveragePoints);
        Assert.Equal(4_000, summary.Routes[1].AveragePoints);
    }

    [Fact]
    public void Who_fished_is_counted()
    {
        var summary = VoyageStats.Summarise([Voyage(1, 1, 1), Voyage(2, 1, 1, played: VoyagePlayer.Player), Voyage(3, 1, 1, played: VoyagePlayer.Both), Voyage(4, 1, 1, played: null)], Now, 0);
        Assert.Equal(2, summary.ByProvenance);
    }

    [Fact]
    public void The_last_ten_voyages_come_newest_first_each_against_the_average()
    {
        var kept = Enumerable.Range(0, 12).Select(i => Voyage(i * 1_000, 1, (uint)(1_000 * (i + 1)))).ToArray();
        var recent = VoyageStats.Recent(kept, 8_000);
        Assert.Equal(10, recent.Count);
        Assert.Equal(Now, recent[0].Voyage.At);
        Assert.Equal(-7_000, recent[0].Difference);
        Assert.Equal(2_000, recent[9].Difference);
    }

    [Fact]
    public void A_voyage_without_points_or_a_period_without_an_average_has_no_difference()
    {
        var recent = VoyageStats.Recent([Voyage(1, 1, null), Voyage(2, 1, 5_000)], 5_000);
        Assert.Null(recent[0].Difference);
        Assert.Equal(0, recent[1].Difference);
        Assert.Null(VoyageStats.Recent([Voyage(2, 1, 5_000)], null)[0].Difference);
    }
}
