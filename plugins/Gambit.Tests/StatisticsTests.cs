using Gambit.Logic;
using TableUI.Logic;
using Xunit;

namespace Gambit.Tests;

public class StatisticsTests
{
    private const long Day = 86400;
    private const long Now = 1_800_000_000;

    private static TriadMatch Match(long daysAgo, int? outcome, bool autoplay = false, uint duty = 0, int? mgp = null, int? cards = null) =>
        new() { Character = 42, At = Now - daysAgo * Day, Outcome = outcome, Autoplay = autoplay, Duty = duty, Mgp = mgp, Cards = cards };

    [Fact]
    public void TheScoreIsTheCardsOnTheBoardPlusTheCardStillInHand()
    {
        // Blue went second: five on the board and the last card in hand make six against four.
        Assert.Equal(1, FinalBoard.Outcome(blueBoard: 5, blueHand: 1, redBoard: 4, redHand: 0));
        Assert.Equal(0, FinalBoard.Outcome(blueBoard: 4, blueHand: 1, redBoard: 5, redHand: 0));
        Assert.Equal(-1, FinalBoard.Outcome(blueBoard: 3, blueHand: 0, redBoard: 6, redHand: 1));
    }

    [Fact]
    public void OnlyAFullBoardGivesAResultAndTheLastRoundDecidesUnderSuddenDeath()
    {
        var board = new FinalBoard();
        board.Observe(placed: 8, blueBoard: 6, blueHand: 1, redBoard: 2, redHand: 1);
        Assert.Null(board.Outcome());
        // A drawn round, then the board is dealt again and the next round is won.
        board.Observe(9, 4, 1, 5, 0);
        Assert.Equal(0, board.Outcome());
        board.Observe(0, 0, 5, 0, 5);
        board.Observe(4, 2, 3, 2, 3);
        Assert.Equal(0, board.Outcome());
        board.Observe(9, 6, 0, 3, 1);
        Assert.Equal(1, board.Outcome());
    }

    [Fact]
    public void AFlipStillAnimatingIsReplacedByTheBoardItSettlesOn()
    {
        var board = new FinalBoard();
        board.Observe(9, 4, 1, 5, 0);
        board.Observe(9, 6, 1, 3, 0);
        Assert.Equal(1, board.Outcome());
    }

    [Fact]
    public void TheSummaryCountsWinsLossesDrawsAndWhoPlayedInThePeriod()
    {
        TriadMatch[] matches = [Match(30, 1), Match(3, 1, autoplay: true), Match(2, -1), Match(2, 0, duty: 195), Match(1, null, autoplay: true)];
        var week = TriadStats.Summarise(matches, Now, 7);
        Assert.Equal(4, week.Matches);
        Assert.Equal((1, 1, 1), (week.Wins, week.Losses, week.Draws));
        Assert.Equal(1 / 3.0, week.WinRate!.Value, 6);
        Assert.Equal(2, week.Autoplay);
        Assert.Equal(2, week.Player);
        Assert.Equal(3, week.Outside);
        Assert.Equal(1, week.InDuty);
        Assert.Equal(5, TriadStats.Summarise(matches, Now, 0).Matches);
    }

    [Fact]
    public void CardsAndMgpStayHiddenUntilTheyWereRead()
    {
        var none = TriadStats.Summarise([Match(1, 1)], Now, 7);
        Assert.Null(none.Cards);
        Assert.Null(none.Mgp);
        Assert.Null(TriadStats.Summarise([], Now, 7).WinRate);
        var read = TriadStats.Summarise([Match(1, 1, mgp: 40, cards: 1), Match(1, -1, mgp: 0), Match(1, 1)], Now, 7);
        Assert.Equal(40, read.Mgp);
        Assert.Equal(1, read.Cards);
    }

    [Fact]
    public void AGambitLineIsReadBackAndACorruptOneSkipped()
    {
        var match = Match(1, -1, autoplay: true, duty: 195, mgp: 12);
        Assert.Equal(match, Records.Parse<TriadMatch>(Records.Line(match)));
        Assert.Null(Records.Parse<TriadMatch>("{\"v\":1,\"c\":42,\"t\":1800000000,\"o\":\"win\"}"));
    }

    [Fact]
    public void ANewDealAfterADecidedBoardIsTheNextMatch()
    {
        var board = new FinalBoard();
        Assert.False(board.Observe(8, 6, 1, 2, 1));
        Assert.False(board.Observe(9, 6, 0, 3, 1));
        // A rematch: the board is dealt again.
        Assert.True(board.Observe(0, 0, 5, 0, 5));
        Assert.False(board.Observe(0, 0, 5, 0, 5));
    }

    [Fact]
    public void ADrawnBoardDealtAgainIsTheSameMatchUnderSuddenDeathOrUnknownRulesOnly()
    {
        var sudden = new FinalBoard();
        sudden.Observe(9, 4, 1, 5, 0, suddenDeath: true);
        Assert.False(sudden.Observe(0, 0, 5, 0, 5, suddenDeath: true));
        var unknown = new FinalBoard();
        unknown.Observe(9, 4, 1, 5, 0);
        Assert.False(unknown.Observe(0, 0, 5, 0, 5));
        var plain = new FinalBoard();
        plain.Observe(9, 4, 1, 5, 0, suddenDeath: false);
        Assert.True(plain.Observe(0, 0, 5, 0, 5, suddenDeath: false));
    }
}
