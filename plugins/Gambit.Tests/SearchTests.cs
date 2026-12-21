using Gambit.Logic;
using Xunit;

namespace Gambit.Tests;

public class SearchTests
{
    [Fact]
    public void HandoverSurvivesATurnFlagFlickerUntilTheBoardAdvances()
    {
        var match = new MatchProgress();
        Assert.Equal(1L, match.Observe(2, 4, 4, true, 0));
        Assert.Null(match.Observe(4, 4, 4, true, 100));
        Assert.Null(match.Observe(4, 4, 4, true, 1000));
        Assert.True(match.Manual);
        Assert.Null(match.Observe(4, 4, 4, false, 1100));
        Assert.Equal(2L, match.Observe(4, 3, 3, true, 1200));
        Assert.True(match.Manual);
        Assert.Equal(3L, match.Observe(6, 2, 2, true, 2400));
        Assert.False(match.Manual);
    }

    [Fact]
    public void ContradictoryBoardHasABoundedWaitThenYieldsTheTurn()
    {
        var match = new MatchProgress();
        Assert.Null(match.Observe(2, 5, 4, true, 0));
        Assert.False(match.Manual);
        Assert.Equal(1L, match.Observe(2, 4, 4, true, 300));
        Assert.Null(match.Observe(4, 4, 4, true, 400));
        Assert.False(match.Manual);
        Assert.Null(match.Observe(4, 4, 4, true, 1300));
        Assert.True(match.Manual);
        Assert.Equal(2L, match.Observe(4, 3, 3, true, 1400));
        Assert.True(match.Manual);
        Assert.Null(match.Observe(5, 2, 3, false, 1500));
        Assert.Equal(3L, match.Observe(6, 2, 2, true, 2000));
        Assert.False(match.Manual);
    }

    [Fact]
    public void FullBoardFlickerNeverRearmsTheNinthPlacement()
    {
        var match = new MatchProgress();
        Assert.Equal(4L, match.Turn(8, 1, 1));
        match.FinishRound();
        Assert.Null(match.Turn(8, 1, 1));
        Assert.Null(match.Turn(6, 2, 2));
        Assert.Equal(5L, match.Turn(0, 5, 5));
    }

    [Fact]
    public void RepaintCannotReplayAnEarlierMoveOrSwitchWhoWentFirst()
    {
        var match = new MatchProgress();
        Assert.Null(match.Turn(0, 4, 5));
        Assert.Equal(0L, match.Turn(0, 5, 5));
        Assert.Null(match.Turn(1, 5, 4));
        Assert.Null(match.Turn(2, 5, 3));
        Assert.Equal(0L, match.Turn(0, 5, 5));
        Assert.Equal(1L, match.Turn(2, 4, 4));
        Assert.Null(match.Turn(0, 5, 5));
        Assert.Equal(1L, match.Turn(2, 4, 4));
        Assert.Equal(4L, match.Turn(8, 1, 1));
        match.FinishRound();
        match.FinishRound();
        Assert.Equal(5L, match.Turn(1, 5, 4));
        Assert.Equal(6L, match.Turn(3, 4, 3));
    }

    [Fact]
    public void EstimatesKeepEveryRevealedCardAndUseOnlyTheProvidedFaces()
    {
        Card[] shown = [default, Strong, default];
        Card[] options = [Weak, new(3,5,4,1), new(6,5,2,7)];
        var hands = Opponents.Sample(shown, options);
        Assert.True(hands.Length > 1);
        Assert.All(hands, hand =>
        {
            Assert.Equal(Strong, hand[1]);
            Assert.Contains(hand[0], options);
            Assert.Contains(hand[2], options);
            Assert.NotEqual(hand[0], hand[2]);
        });
        Assert.Equal(hands, Opponents.Sample(shown, options));
    }
    [Fact]
    public void ThreeOpenCannotUseFiveFaces()
    {
        var turn = new Position(new Piece[9], [Weak,Strong,Weak,Strong,Weak], [Weak,Weak,Weak,Weak,Weak], Rules.ThreeOpen);
        Assert.Null(Search.Best(turn));
    }
    [Fact]
    public void LaggingTurnFlagCannotPlayForTheOtherSide()
    {
        Piece[] board = new Piece[9];
        board[0] = new(Weak,true);
        var turn = new Position(board, [Weak,Weak,Weak,Strong], new Card[5], Rules.None);
        Assert.Null(Search.Best(turn));
    }
    [Fact]
    public void AnimationAndRuleChangesInvalidateAdvice()
    {
        var turn = new Position(new Piece[9], [Weak,Strong,Weak,Strong,Weak], new Card[5], Rules.None);
        Assert.True(turn.SameAs(turn with { Hand = turn.Hand.ToArray() }));
        Assert.False(turn.SameAs(turn with { Forced = 3 }));
        Assert.False(turn.SameAs(turn with { Rules = Rules.Reverse }));
        Assert.False(turn.SameAs(turn with { Opponent = [Strong,default,default,default,default] }));
        Assert.Null(Search.Best(turn with { Hand = [new(11,2,2,2),Strong,Weak,Strong,Weak] }));
    }
    [Fact]
    public void CardMappingAndPlacementUseTheGameSlotRatherThanTheCompactHandIndex()
    {
        Assert.Equal(new Card(4,2,3,4), MatchInput.Face(4,4,3,2,0));
        Assert.Equal(0x00030008u, MatchInput.Placement(3,8));
        Assert.Null(MatchInput.Placement(5,1));
        Assert.Null(MatchInput.Placement(1,9));
        Assert.Equal(3, MatchInput.Forced([false, false, false, true, false]));
        Assert.Null(MatchInput.Forced([true, true, false, false, false]));
    }
    [Fact]
    public void HiddenCardsUseDeterministicEstimatesWithoutChangingEitherHand()
    {
        Card[] theirs = [default];
        Piece[] board = Enumerable.Range(0, 9).Select(i => new Piece(Weak, i < 3)).ToArray();
        board[0] = board[1] = default;
        var turn = new Position(board, [Strong, Weak], theirs, Rules.None);
        Card[] pool = [Weak, Strong];
        var move = Search.Best(turn, pool)!;
        Assert.InRange(move.Score, -5000, 5000);
        Assert.Equal(move, Search.Best(turn, pool));
        Assert.All(theirs, card => Assert.True(card.Empty));
        Assert.Null(Search.Best(turn with { Rules = Rules.AllOpen }, pool));
    }
    [Fact]
    public void ForcedSlotMustBeAvailableAndOrderStartsWithTheFirstRemainingCard()
    {
        Piece[] board = new Piece[9];
        board[0] = new(Weak, false);
        var turn = new Position(board, [Weak, Strong, Weak, Weak, Weak], [Weak, Weak, Weak, Weak], Rules.Chaos, 3);
        Assert.Equal(3, Search.Best(turn)!.Slot);
        Assert.Null(Search.Best(turn with { Forced = -1 }));
        Assert.Null(Search.Best(turn with { Forced = 5 }));
        Assert.Equal(0, Search.Best(turn with { Rules = Rules.Order, Forced = -1 })!.Slot);
        Assert.Null(Search.Best(turn with { Rules = Rules.Roulette }));
    }

    [Fact]
    public void AvoidsAnImmediateFlipThatGivesTheLastPlayerAWinningReply()
    {
        // At 0, the strong top edge is wasted and the weak bottom is taken from 3.
        // At 3 it captures 4, protects against 0 and wins.
        Piece[] board = [default, new(Weak,false), new(Strong,true),
            default, new(Weak,false), new(Strong,true),
            new(Strong,true), new(Strong,false), new(Strong,false)];
        var attack = new Card(9, 6, 1, 1);
        var reply = new Card(7, 1, 3, 1);
        var turn = new Position(board, [attack, Weak], [reply], Rules.AllOpen);
        Assert.Equal(3, Search.Best(turn)!.Cell);
    }
    private static readonly Card Weak = new(2, 2, 2, 2);
    private static readonly Card Strong = new(8, 8, 8, 8);

    [Fact]
    public void FinalMoveCountsTheUnplayedTenthCard()
    {
        Piece[] board = Enumerable.Range(0, 9).Select(i => new Piece(Weak, i < 2)).ToArray();
        board[8] = default;
        var turn = new Position(board, [default, default, Strong, default, default], [Weak], Rules.None);
        var move = Search.Best(turn)!;
        Assert.Equal(2, move.Slot);
        Assert.Equal(8, move.Cell);
        Assert.Equal(2, move.Flips);
        Assert.Equal(0, move.Score);
        Assert.True(board[8].Card.Empty);
    }
}
