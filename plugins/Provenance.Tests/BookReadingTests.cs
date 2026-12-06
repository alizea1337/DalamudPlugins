using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class BookReadingTests
{
    private static readonly DateTime T0 = new(2026, 12, 6, 21, 54, 9, DateTimeKind.Utc);
    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void AUseTheGameDroppedIsTriedAgainOnceTheCharacterIsFree()
    {
        // The tester's order: the Dravania tome was used the moment Coerthas counted as learned, and nothing happened.
        var r = new BookReading();
        r.Start(At(0));
        Assert.Equal(ReadMove.Wait, r.Next(At(0), learned: false, free: true, yesNoUp: false).Move);
        Assert.Equal(ReadMove.Use, r.Next(At(1), learned: false, free: true, yesNoUp: false).Move);
        r.Used(At(1), accepted: true, refusal: 0);
        // No cast follows, the book is not learned: once that has lasted long enough, the book is used again.
        Assert.Equal(ReadMove.Wait, r.Next(At(2), learned: false, free: true, yesNoUp: false).Move);
        var again = r.Next(At(1 + BookReading.Settle.TotalSeconds + 0.1), learned: false, free: true, yesNoUp: false);
        Assert.Equal(ReadMove.Use, again.Move);
        Assert.Equal(2, again.Attempt);
    }

    [Fact]
    public void NothingIsUsedWhileTheLastBooksCastAndLockAreStillOn()
    {
        var r = new BookReading();
        r.Start(At(0));
        // Coerthas just counted as learned; its cast and the lock after it are still on for a moment.
        for (var t = 0.0; t < 1; t += 0.1) Assert.Equal(ReadMove.Wait, r.Next(At(t), learned: false, free: false, yesNoUp: false).Move);
        Assert.Equal(ReadMove.Wait, r.Next(At(1), learned: false, free: true, yesNoUp: false).Move);
        Assert.Equal(ReadMove.Use, r.Next(At(1 + BookReading.FreeFor.TotalSeconds), learned: false, free: true, yesNoUp: false).Move);
    }

    [Fact]
    public void ACastThatEndsInTheBookLearnedIsNotUsedAgain()
    {
        var r = new BookReading();
        r.Start(At(0));
        r.Next(At(0), learned: false, free: true, yesNoUp: false);
        Assert.Equal(ReadMove.Use, r.Next(At(1), learned: false, free: true, yesNoUp: false).Move);
        r.Used(At(1), accepted: true, refusal: 0);
        // The two-second cast, then a slow answer from the server: still the same use.
        for (var t = 1.1; t < 3.1; t += 0.1) Assert.Equal(ReadMove.Wait, r.Next(At(t), learned: false, free: false, yesNoUp: false).Move);
        Assert.Equal(ReadMove.Wait, r.Next(At(3.1), learned: false, free: true, yesNoUp: false).Move);
        Assert.Equal(ReadMove.Wait, r.Next(At(5), learned: false, free: true, yesNoUp: false).Move);
        Assert.Equal(ReadMove.Learned, r.Next(At(5.2), learned: true, free: true, yesNoUp: false).Move);
    }

    [Fact]
    public void AUseTheGameRefusesIsTriedAgainSoonAndAfterTheLastTryItGivesUpWithTheGamesReason()
    {
        var r = new BookReading();
        r.Start(At(0));
        r.Next(At(0), learned: false, free: true, yesNoUp: false);
        var t = 1.0;
        for (var i = 1; i <= BookReading.MaxTries; i++)
        {
            var d = r.Next(At(t), learned: false, free: true, yesNoUp: false);
            Assert.Equal(ReadMove.Use, d.Move);
            Assert.Equal(i, d.Attempt);
            r.Used(At(t), accepted: false, refusal: 579);
            Assert.Equal(ReadMove.Wait, r.Next(At(t + 0.1), learned: false, free: true, yesNoUp: false).Move);
            t += BookReading.RefusedGap.TotalSeconds;
        }
        var end = r.Next(At(t), learned: false, free: true, yesNoUp: false);
        Assert.Equal(ReadMove.GiveUp, end.Move);
        Assert.Equal(ReadFailure.Refused, end.Failure);
        Assert.Equal(579u, end.Status);
    }

    [Fact]
    public void UsesThatDoNothingGiveUpAfterTheLastTry()
    {
        var r = new BookReading();
        r.Start(At(0));
        var moves = Run(r, seconds: 30, learned: _ => false, free: _ => true);
        Assert.Equal(BookReading.MaxTries, moves.Uses);
        Assert.Equal(ReadMove.GiveUp, moves.Last.Move);
        Assert.Equal(ReadFailure.NoEffect, moves.Last.Failure);
    }

    [Fact]
    public void ACharacterThatNeverGetsFreeEndsTheWaitWithAReason()
    {
        var r = new BookReading();
        r.Start(At(0));
        var moves = Run(r, seconds: 60, learned: _ => false, free: _ => false);
        Assert.Equal(0, moves.Uses);
        Assert.Equal(ReadMove.GiveUp, moves.Last.Move);
        Assert.Equal(ReadFailure.Busy, moves.Last.Failure);
        Assert.True(moves.EndedAt <= BookReading.Patience.TotalSeconds + 0.2);
    }

    [Fact]
    public void AYesNoThatIsUpIsLeftAloneNothingIsUsedAndItEndsTheWait()
    {
        var r = new BookReading();
        r.Start(At(0));
        for (var t = 0.0; t < BookReading.OthersQuestion.TotalSeconds; t += 0.5)
            Assert.Equal(ReadMove.Wait, r.Next(At(t), learned: false, free: true, yesNoUp: true).Move);
        var end = r.Next(At(BookReading.OthersQuestion.TotalSeconds + 0.1), learned: false, free: true, yesNoUp: true);
        Assert.Equal(ReadMove.GiveUp, end.Move);
        Assert.Equal(ReadFailure.OthersQuestion, end.Failure);
    }

    [Fact]
    public void TheSecondTryThatWorksEndsInLearned()
    {
        var r = new BookReading();
        r.Start(At(0));
        // The first use is dropped; the second casts and teaches the book.
        double? secondUse = null;
        var moves = Run(r, seconds: 30, learned: t => secondUse is { } s && t > s + 2.6,
            free: t => secondUse is not { } s || t < s || t > s + 2.0, onUse: (n, t) => { if (n == 2) secondUse = t; });
        Assert.Equal(2, moves.Uses);
        Assert.Equal(ReadMove.Learned, moves.Last.Move);
    }

    private sealed record RunResult(int Uses, ReadDecision Last, double EndedAt);

    /// <summary>Ticks every tenth of a second until the reading ends (learned or given up) or the time runs out; every use is accepted.</summary>
    private static RunResult Run(BookReading r, double seconds, Func<double, bool> learned, Func<double, bool> free, Action<int, double>? onUse = null)
    {
        var uses = 0;
        var last = new ReadDecision(ReadMove.Wait);
        var t = 0.0;
        for (; t <= seconds; t = Math.Round(t + 0.1, 1))
        {
            last = r.Next(At(t), learned(t), free(t), yesNoUp: false);
            if (last.Move is ReadMove.Learned or ReadMove.GiveUp) break;
            if (last.Move != ReadMove.Use) continue;
            uses++;
            onUse?.Invoke(uses, t);
            r.Used(At(t), accepted: true, refusal: 0);
        }
        return new RunResult(uses, last, t);
    }
}
