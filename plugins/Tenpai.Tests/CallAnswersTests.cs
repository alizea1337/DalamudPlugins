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
