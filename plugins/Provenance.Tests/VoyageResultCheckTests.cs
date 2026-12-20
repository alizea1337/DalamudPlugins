using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

public class VoyageResultCheckTests
{
    private static readonly VoyageResultRead Unfilled = new(0, 0, 0, 0);
    private static readonly (int, int, uint) Table = (6, 2, 13_171);

    [Fact]
    public void The_reported_impossible_score_is_never_trusted()
    {
        // 0.52.1 report: "Voyage complete. 805,909,363 points." (0x30093373) read from the director on the first Finished frame.
        var junk = new VoyageResultRead(805_909_363, 41_250, 120, 35);
        Assert.False(VoyageResultCheck.Trusted(junk));
        Assert.Equal(VoyageResultSource.None, VoyageResultCheck.Choose(junk, null, Table));
    }

    [Fact]
    public void The_directors_result_is_used_only_when_it_agrees_with_the_players_row_of_the_results_table()
    {
        var real = new VoyageResultRead(13_171, 412_000, 151, 82);
        Assert.Equal(VoyageResultSource.Director, VoyageResultCheck.Choose(real, null, Table));
        Assert.Equal(VoyageResultSource.None, VoyageResultCheck.Choose(Unfilled, null, Table));
        // Plausible but disagreeing, a table not filled yet, a row outside it, or points left at 0: not a result.
        Assert.Equal(VoyageResultSource.None, VoyageResultCheck.Choose(real with { Points = 4_660 }, null, Table));
        Assert.Equal(VoyageResultSource.None, VoyageResultCheck.Choose(real, null, (0, 0, 13_171)));
        Assert.Equal(VoyageResultSource.None, VoyageResultCheck.Choose(real, null, (2, 2, 13_171)));
        Assert.Equal(VoyageResultSource.None, VoyageResultCheck.Choose(real with { Points = 0 }, null, (6, 2, 0)));
    }

    [Fact]
    public void The_result_window_wins_over_the_director_and_stands_in_for_a_director_that_is_not_filled_yet()
    {
        var window = new VoyageResultRead(13_171, 412_000, 151, 82);
        Assert.Equal(VoyageResultSource.Window, VoyageResultCheck.Choose(new VoyageResultRead(805_909_363, 0, 0, 0), window));
        Assert.Equal(VoyageResultSource.Window, VoyageResultCheck.Choose(new VoyageResultRead(13_171, 1, 1, 1), window, Table));
        Assert.Equal(VoyageResultSource.Director, VoyageResultCheck.Choose(window, Unfilled, Table));
        // A window up before its values are is not a result.
        Assert.Equal(VoyageResultSource.None, VoyageResultCheck.Choose(Unfilled, Unfilled));
        Assert.Equal(VoyageResultSource.None, VoyageResultCheck.Choose(Unfilled, new VoyageResultRead(70_000, 0, 0, 0)));
    }

    [Fact]
    public void A_result_counts_only_once_it_has_held_still_for_a_second()
    {
        var settle = new VoyageResultSettle();
        var filling = new VoyageResultRead(4_660, 0, 0, 0);
        var real = new VoyageResultRead(13_171, 412_000, 151, 82);
        Assert.False(settle.Observe(VoyageResultSource.Director, filling, 10.0));
        Assert.False(settle.Observe(VoyageResultSource.Director, real, 10.2));
        Assert.False(settle.Observe(VoyageResultSource.Director, real, 11.1));
        Assert.True(settle.Observe(VoyageResultSource.Director, real, 11.2));
        // The window taking over starts the hold again; a read that is no longer usable forgets it.
        Assert.False(settle.Observe(VoyageResultSource.Window, real, 11.3));
        Assert.False(settle.Observe(VoyageResultSource.None, default, 12.5));
        Assert.False(settle.Observe(VoyageResultSource.Window, real, 12.6));
    }

    [Theory]
    [InlineData(65_535u, 0u, 0, 0, true)]
    [InlineData(65_536u, 0u, 0, 0, false)]
    [InlineData(5_000u, 20_000_001u, 0, 0, false)]
    [InlineData(5_000u, 0u, 4_000, 4_000, true)]
    [InlineData(5_000u, 0u, 4_001, 0, false)]
    [InlineData(5_000u, 0u, 0, 4_001, false)]
    [InlineData(0u, 250_000u, 40, 20, true)]
    public void Every_field_must_look_like_a_voyage_reward(uint points, uint experience, int purple, int orange, bool trusted)
        => Assert.Equal(trusted, VoyageResultCheck.Trusted(new VoyageResultRead(points, experience, purple, orange)));

    [Theory]
    [InlineData(4_210u, 4_210u)]
    [InlineData(805_909_363u, 0u)]
    public void A_live_score_that_cannot_be_a_score_reads_as_none(uint raw, uint shown)
        => Assert.Equal(shown, VoyageResultCheck.LivePoints(raw));
}
