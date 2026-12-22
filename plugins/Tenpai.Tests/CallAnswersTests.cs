using TableUI.Logic;
using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public sealed class CallAnswersTests
{
    private static readonly Reading Closed = new() { State = EmjState.Others };
    private static readonly Reading Pon = Closed with { Popup = true, Options = [Call.Pon, Call.Pass] };

    [Theory]
    // The player passes, picks a chi, takes a tile or discards one: whatever it was, the table is in their hands.
    [InlineData(11, 1, false)]
    [InlineData(12, 0, false)]
    [InlineData(15, 76041, false)]
    [InlineData(7, 13, false)]
    // Something the window sends by itself.
    [InlineData(8, 0, true)]
    [InlineData(null, 0, true)]
    public void AnAnswerIsRepeatedOnlyWhileThePlayerHasDoneNothingSince(int? op, int value, bool repeated)
    {
        var gate = new TurnGate();
        var answers = new CallAnswers();
        gate.Begin(8);
        answers.Hear(8, [], Pon);
        gate.Take(8, 0, true);
        Assert.True(gate.Take(8, 450, true));
        answers.Give(8, Call.Pon, 0);
        // The list is still on screen all along.
        answers.Hear(8, op is { } heard ? [(heard, value)] : [], Pon);
        answers.Hear(8, [], Pon);
        Assert.Equal(repeated, answers.Repeats(8, Call.Pon, 0) && gate.Again(8, 1530));
    }

    [Fact]
    public void OnlyTheSameAnswerToTheSameQuestionIsARepeat()
    {
        var answers = new CallAnswers();
        Assert.False(answers.Repeats(8, Call.Pon, 0));
        answers.Give(8, Call.Pon, 0);
        Assert.True(answers.Repeats(8, Call.Pon, 0));
        Assert.False(answers.Repeats(8, Call.Pass, 1));
        Assert.False(answers.Repeats(8, Call.Pon, 1));
        Assert.False(answers.Repeats(12, Call.Pon, 0));
    }

    [Theory]
    [InlineData(11, true)]
    [InlineData(12, true)]
    // A tile taken or let go of answers no call: RaiseWatch says whether it holds the turn.
    [InlineData(15, false)]
    [InlineData(7, false)]
    [InlineData(8, false)]
    public void AQuestionThePlayerHasAnsweredIsNotAnsweredAgainThoughItsListIsStillUp(int op, bool byHand)
    {
        var answers = new CallAnswers();
        answers.Hear(8, [], Pon);
        Assert.False(answers.ByHand(8));
        answers.Hear(8, [(op, 1)], Pon);
        answers.Hear(8, [], Pon);
        Assert.Equal(byHand, answers.ByHand(8));
        // The next question is open again.
        answers.Hear(12, [], Pon);
        Assert.False(answers.ByHand(12));
    }

    private static readonly Reading Turn = new() { State = EmjState.OwnTurn };
    private static readonly Reading Win = Turn with { Popup = true, Options = [Call.Tsumo, Call.Pass] };

    [Theory]
    // Closed at once by the click: nothing is on offer any more, or the values still name an older call.
    [InlineData(1, false, false, true)]
    [InlineData(1, false, true, true)]
    [InlineData(1, true, false, true)]
    // The win taken, or no line of the list at all.
    [InlineData(0, false, false, false)]
    [InlineData(0, true, false, false)]
    [InlineData(2, false, false, false)]
    [InlineData(-1, false, false, false)]
    public void AWinThePlayerPassesIsToldFromTheListAsItWasBeforeTheClick(int line, bool stillUp, bool oldNames, bool passed)
    {
        var answers = new CallAnswers();
        answers.Hear(8, [], Turn);
        answers.Hear(8, [], Win);
        // Unreadable for a moment, as while it updates.
        answers.Hear(8, [], Turn);
        Assert.False(answers.WinPassed(8));
        answers.Hear(8, [(11, line)], stillUp ? Win : oldNames ? Turn with { Options = [Call.Pass, Call.Ron] } : Turn);
        Assert.Equal(passed, answers.WinPassed(8));
        answers.Hear(8, [], Turn);
        Assert.Equal(passed, answers.WinPassed(8));
        // The last click counts.
        if (stillUp) answers.Hear(8, [(11, 0)], Turn);
        Assert.Equal(passed && !stillUp, answers.WinPassed(8));
        // It is about this turn only.
        answers.Hear(12, [], Turn);
        Assert.False(answers.WinPassed(12));
    }

    [Fact]
    public void AListNeverSeenOnScreenPassesNoWin()
    {
        // Names alone can be left from an earlier call: a win thrown away for them would be lost.
        var answers = new CallAnswers();
        answers.Hear(8, [], Win);
        answers.Hear(12, [], Turn with { Options = [Call.Tsumo, Call.Pass] });
        answers.Hear(12, [(11, 1)], Turn with { Options = [Call.Tsumo, Call.Pass] });
        Assert.False(answers.WinPassed(12));
        // Another call passed is no win passed.
        answers.Hear(16, [], Win with { Options = [Call.Riichi, Call.Pass] });
        answers.Hear(16, [(11, 1)], Turn);
        Assert.False(answers.WinPassed(16));
    }

    [Fact]
    public void AWinTenpaiPassesCountsToo()
    {
        var answers = new CallAnswers();
        answers.Hear(8, [], Win);
        answers.Give(8, Call.Pass, 1);
        Assert.True(answers.WinPassed(8));
        answers.Hear(12, [], Win);
        answers.Give(12, Call.Tsumo, 0);
        Assert.False(answers.WinPassed(12));
        answers.Hear(16, [], Pon);
        answers.Give(16, Call.Pass, 1);
        Assert.False(answers.WinPassed(16));
    }

    [Theory]
    [InlineData("Kan Pass", true)]
    [InlineData("Kan Tsumo Pass", false)]
    // The win's list with lines that can't be read yet: the names the values have for it are an older list's.
    [InlineData("Unknown Unknown", false)]
    [InlineData("Unknown Pass", false)]
    [InlineData("Kan", false)]
    // The question about another player's tile, still closing as the own turn starts.
    [InlineData("Pon Kan Pass", false)]
    [InlineData("Pon Pass", false)]
    public void OnlyTheTurnsOwnListReadWholeSaysThatNoWinIsOnOffer(string lines, bool winless)
    {
        var listed = lines.Split(' ').Select(Enum.Parse<Call>).ToArray();
        var named = Turn with { Options = [Call.Kan, Call.Pass] };
        var answers = new CallAnswers();
        answers.Hear(8, [], named);
        Assert.False(answers.Winless(8));
        var table = named with { Popup = true, Options = Board.OnOffer(named.Options, listed), Listed = listed };
        answers.Hear(8, [], table);
        Assert.Equal(winless, answers.Winless(8));
        // Passed and gone, it still says so for this turn, and for no other.
        answers.Give(8, Call.Pass, table.Options.Length - 1);
        answers.Hear(8, [], Turn);
        Assert.Equal(winless, answers.Winless(8));
        Assert.False(answers.Winless(12));
        // The win's list after all.
        answers.Hear(8, [], Win with { Listed = [Call.Tsumo, Call.Pass] });
        Assert.False(answers.Winless(8));
    }

    [Fact]
    public void AnAnswerHeardOnceTheNextTurnIsOnBelongsToTheLastOneUnlessAListIsUpAlready()
    {
        // The player calls a kan: its replacement tile may bring the win, and that list is Tenpai's to answer.
        var answers = new CallAnswers();
        answers.Hear(8, [], Pon);
        answers.Hear(12, [(11, 0)], Closed with { State = EmjState.OwnTurn });
        Assert.False(answers.ByHand(12));
        // With the next list up in the same reading the click may have been meant for that one.
        answers.Hear(16, [(11, 1)], Pon);
        Assert.True(answers.ByHand(16));
    }
}
