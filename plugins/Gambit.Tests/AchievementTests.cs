using Gambit.Logic;
using Xunit;

namespace Gambit.Tests;

public class AchievementTests
{
    // Triple Team I-IX as the Achievement sheet has them (key 353, Data[0]), given out of order on purpose.
    private static readonly Tier[] Team = [.. new[] { 30, 1, 41, 50, 60, 70, 92, 107, 123 }.Select((n, i) => new Tier($"T{n}", $"T{n}", n))];

    [Fact]
    public void ProgressCountsTheTiersReachedAndNamesTheNext()
    {
        var p = Tiers.Progress(45, Team);
        Assert.Equal(3, p.Reached);
        Assert.Equal(9, p.Total);
        Assert.Equal(50, p.Next!.Need);
        Assert.Equal(5, p.Left);
    }

    [Fact]
    public void NothingYetOrEverythingDone()
    {
        var none = Tiers.Progress(0, Team);
        Assert.Equal(0, none.Reached);
        Assert.Equal(1, none.Next!.Need);
        Assert.Equal(1, none.Left);

        var all = Tiers.Progress(130, Team);
        Assert.Equal(9, all.Reached);
        Assert.Null(all.Next);
        Assert.Equal(0, all.Left);
    }

    [Fact]
    public void ATierIsReachedAtExactlyItsCount()
    {
        Assert.Equal(2, Tiers.Progress(30, Team).Reached);
        Assert.Equal(41, Tiers.Progress(30, Team).Next!.Need);
    }
}
