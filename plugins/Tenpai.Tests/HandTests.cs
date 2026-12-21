using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public class HandTests
{
    [Theory]
    [InlineData(76001, 0, false)]
    [InlineData(76040, -1, false)]
    [InlineData(76055, 14, false)]
    [InlineData(76076, 13, true)]
    [InlineData(76117, 22, true)]
    [InlineData(76118, -1, false)]
    public void ReadsAllThreeTileSets(int icon, int kind, bool red)
    {
        Assert.Equal(kind, Tile.Decode(icon).Kind);
        Assert.Equal(red, Tile.Decode(icon).Red);
    }

    [Fact]
    public void RecommendsAnExactSlotAndSubtractsVisibleCopies()
    {
        var hand = Hand("123456m 789p 45s 22z 7z").Select(i => new Tile(i)).ToArray();
        var best = Adviser.Rank(hand, Hand("336s"))[0];
        Assert.Equal(13, best.Index);
        Assert.Equal(0, best.Distance);
        Assert.Equal(5, best.Copies);
        Assert.Equal(Hand("36s"), best.Improving);
    }

    [Fact]
    public void KeepTheRedFiveAndRefuseIncompleteOrImpossibleHands()
    {
        Tile[] hand = [new(4,true), new(4), new(4), new(4), new(27)];
        Assert.DoesNotContain(Adviser.Rank(hand, []), m => m.Index == 0);
        Assert.Empty(Adviser.Rank(hand, [4]));
        Assert.Empty(Adviser.Rank(hand[..4], []));
    }

    [Fact]
    public void FoldsToAConfirmedSafeTileAgainstRiichiWhenFarAway()
    {
        var hand = Hand("12479m 1368p 238s 17z").Select(i => new Tile(i)).ToArray();
        var advice = Adviser.Rank(hand, [1], threats: [[1]]);
        Assert.True(advice[0].Defensive);
        Assert.Equal(1, advice[0].Index);
    }

    [Fact]
    public void AvoidsFuritenWhenThereIsAnotherLiveWait()
    {
        var hand = Hand("123m 123p 123s 44z 457s").Select(i => new Tile(i)).ToArray();
        var advice = Adviser.Rank(hand, Hand("3s"), ownRiver: Hand("3s"));
        Assert.Contains(advice, m => m.Furiten);
        Assert.False(advice[0].Furiten);
    }

    [Fact]
    public void DoraWrapsWithinEachSuitWindAndDragonGroupOnlyInTraditionalMode()
    {
        int[] visible = Hand("9m 9p 9s 47z");
        Assert.Empty(Tile.Bonus(visible, 0));
        Assert.Equal(visible, Tile.Bonus(visible, 1));
        Assert.Equal(Hand("1m 1p 1s 15z"), Tile.Bonus(visible, 2));
    }

    internal static int[] Hand(string notation) => notation.Split(' ')
        .SelectMany(group => group[..^1].Select(c => 9 * "mpsz".IndexOf(group[^1]) + c - '1')).ToArray();
}
