using Gambit.Logic;
using Xunit;

namespace Gambit.Tests;

public class BoardTests
{
    private static Card Flat(int n, int type = 0) => new(n, n, n, n, type);

    [Theory]
    [InlineData(Rules.Same, 6, 4)]
    [InlineData(Rules.Plus, 4, 6)]
    public void FriendlyMatchCanTriggerACombo(Rules rule, int top, int right)
    {
        Piece[] board = new Piece[9];
        board[1] = new(Flat(6), true);
        board[5] = new(Flat(4), false);
        board[8] = new(Flat(3), false);
        Assert.Equal(2, Board.Play(board, 4, new(top, right, 2, 1), true, rule));
        Assert.True(board[8].Blue);
    }

    [Theory]
    [InlineData(Rules.Reverse, 2, 4, 1)]
    [InlineData(Rules.Reverse, 4, 4, 0)]
    [InlineData(Rules.FallenAce, 1, 10, 1)]
    [InlineData(Rules.FallenAce | Rules.Reverse, 10, 1, 1)]
    [InlineData(Rules.Ascension, 5, 6, 0)]
    [InlineData(Rules.Ascension, 6, 6, 1)]
    [InlineData(Rules.Descension, 7, 6, 0)]
    public void CaptureDependsOnRulesAndPriorTypeCount(Rules rules, int attack, int defence, int flips)
    {
        Piece[] board = new Piece[9];
        board[0] = new(Flat(4, 1), false);
        board[4] = new(Flat(defence), false);
        Assert.Equal(flips, Board.Play(board, 5, Flat(attack, 1), true, rules));
    }

    [Fact]
    public void PlayFlipsOnlyWeakerAdjacentEdgesAndCannotWrapRows()
    {
        Piece[] board = new Piece[9];
        board[0] = new(Flat(4), false);
        board[2] = new(Flat(2), false);
        board[4] = new(Flat(5), false);
        board[6] = new(Flat(6), false);
        int captures = Board.Play(board, 3, new(5,5,4,10), true, Rules.None);
        Assert.Equal(1, captures);
        Assert.True(board[0].Blue);
        Assert.False(board[2].Blue);
        Assert.False(board[4].Blue);
        Assert.False(board[6].Blue);
    }
}
