using TableUI.Logic;
using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public sealed class MatchEndTests
{
    [Fact]
    public void TheMatchClockRunsThroughEveryHandsResultAndStopsAtTheFinalResults()
    {
        var span = new MatchSpan();
        // Two hands as the live log shows them: play, end of hand (32), hand result (29), score transfer (27), next deal.
        int[] states = [2, 6, 9, 32, 29, 27, 2, 6, 32, 29, 27];
        long now = 0;
        foreach (int state in states)
        {
            span.Seen(MahjongStats.MatchOver(["Emj"]), now += 1000);
            Assert.Equal(MatchPhase.Playing, span.Phase);
        }
        Assert.Equal(10000, span.Elapsed(now));
        Assert.Equal(MatchStep.Over, span.Seen(MahjongStats.MatchOver(["Emj", "EmjRankResult"]), now += 1000));
        Assert.Equal(11000, span.Elapsed(now + 5000));
    }

    [Fact]
    public void OnlyTheFinalResultWindowsEndTheMatch()
    {
        Assert.False(MahjongStats.MatchOver([]));
        Assert.False(MahjongStats.MatchOver(["Emj"]));
        Assert.True(MahjongStats.MatchOver(["Emj", "EmjTotalResult"]));
        Assert.True(MahjongStats.MatchOver(["EmjRankResult"]));
    }

    [Fact]
    public void ATableThatClosesAfterAHandHasAResultAndOneThatClosesInPlayWasLeft()
    {
        Assert.True(MahjongStats.EndedAfterHand(27));
        Assert.True(MahjongStats.EndedAfterHand(29));
        Assert.True(MahjongStats.EndedAfterHand(32));
        Assert.False(MahjongStats.EndedAfterHand(6));
        Assert.False(MahjongStats.EndedAfterHand(9));
    }

    [Fact]
    public void TheOwnPanelIsTheBottomRightOne()
    {
        // Nodes 38, 40, 42, 44 as the live report placed them.
        Assert.Equal(0, MahjongStats.OwnPanel([(1897, 777), (1897, 567), (1001, 371), (1001, 697)]));
        Assert.Equal(2, MahjongStats.OwnPanel([(1001, 371), (1897, 567), (1897, 777), (1001, 697)]));
        // Bottom-most but on the left, or two at the same height: unsure.
        Assert.Null(MahjongStats.OwnPanel([(1001, 777), (1897, 567), (1001, 371), (1897, 697)]));
        Assert.Null(MahjongStats.OwnPanel([(1897, 777), (1897, 777), (1001, 371), (1001, 697)]));
        Assert.Equal(0, MahjongStats.OwnPanel([(1890, 777), (1897, 567), (1001, 371), (1003, 697)]));
        Assert.Null(MahjongStats.OwnPanel([(1897, 777), (1897, 567)]));
    }
}
