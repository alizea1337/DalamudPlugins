using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class BookReadingTests
{
    private static readonly DateTime T0 = new(2026, 12, 6, 21, 54, 9, DateTimeKind.Utc);
    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    private static BookReading Started(int inBags = 1)
    {
        var r = new BookReading();
        r.Start(At(0), inBags);
        return r;
    }

    private static ReadDecision Free(BookReading r, double t, int inBags = 1) => r.Next(At(t), learned: false, free: true, yesNoUp: false, inBags);
    private static ReadDecision Busy(BookReading r, double t, int inBags = 1) => r.Next(At(t), learned: false, free: false, yesNoUp: false, inBags);

    [Fact]
    public void AUseTheGameDroppedIsTriedAgainOnceTheCharacterIsFree()
    {
        // The tester's order: the Dravania tome was used the moment Coerthas counted as learned, and nothing happened.
        var r = Started();
        Assert.Equal(ReadMove.Wait, Free(r, 0).Move);
        Assert.Equal(ReadMove.Use, Free(r, 1).Move);
        r.Used(At(1), accepted: true, refusal: 0);
        // No cast follows, the book is not learned: once that has lasted long enough, the book is used again.
        Assert.Equal(ReadMove.Wait, Free(r, 2).Move);
        var again = Free(r, 1 + BookReading.Settle.TotalSeconds + 0.1);
        Assert.Equal(ReadMove.Use, again.Move);
        Assert.Equal(2, again.Attempt);
    }

    [Fact]
    public void NothingIsUsedWhileTheLastBooksCastAndLockAreStillOn()
    {
        var r = Started();
        // Coerthas just counted as learned; its cast and the lock after it are still on for a moment.
        for (var t = 0.0; t < 1; t += 0.1) Assert.Equal(ReadMove.Wait, Busy(r, t).Move);
        Assert.Equal(ReadMove.Wait, Free(r, 1).Move);
        Assert.Equal(ReadMove.Use, Free(r, 1 + BookReading.FreeFor.TotalSeconds).Move);
    }

    [Fact]
    public void ACastThatEndsInTheBookLearnedIsNotUsedAgain()
    {
        var r = Started();
        Free(r, 0);
        Assert.Equal(ReadMove.Use, Free(r, 1).Move);
        r.Used(At(1), accepted: true, refusal: 0);
        // The two-second cast, then a slow answer from the server: still the same use.
        for (var t = 1.1; t < 3.1; t += 0.1) Assert.Equal(ReadMove.Wait, Busy(r, t).Move);
        Assert.Equal(ReadMove.Wait, Free(r, 3.1).Move);
        Assert.Equal(ReadMove.Wait, Free(r, 5).Move);
        Assert.Equal(ReadMove.Learned, r.Next(At(5.2), learned: true, free: true, yesNoUp: false, inBags: 0).Move);
    }

    [Fact]
    public void RefusedUsesAreTriedAgainAfterOneTwoAndFourSecondsThenItGivesUpWithTheGamesReason()
    {
        var r = Started();
        var uses = new System.Collections.Generic.List<double>();
        var d = new ReadDecision(ReadMove.Wait);
        for (var t = 0.0; t < 60; t = Math.Round(t + 0.1, 1))
        {
            d = Free(r, t);
            if (d.Move == ReadMove.GiveUp) break;
            if (d.Move != ReadMove.Use) continue;
            uses.Add(t);
            r.Used(At(t), accepted: false, refusal: 579);
        }
        // Free from the start: the first use half a second in, then 1 s, 2 s and 4 s apart; the last refusal ends it.
        Assert.Equal(new[] { 0.5, 1.5, 3.5, 7.5 }, uses);
        Assert.Equal(BookReading.MaxTries, uses.Count);
        Assert.Equal(ReadMove.GiveUp, d.Move);
        Assert.Equal(ReadFailure.Refused, d.Failure);
        Assert.Equal(579u, d.Status);
    }

    [Fact]
    public void UsesThatDoNothingGiveUpAfterTheLastTry()
    {
        var moves = Run(Started(), seconds: 60, learned: _ => false, free: _ => true);
        Assert.Equal(BookReading.MaxTries, moves.Uses);
        Assert.Equal(ReadMove.GiveUp, moves.Last.Move);
        Assert.Equal(ReadFailure.NoEffect, moves.Last.Failure);
    }

    [Fact]
    public void ACharacterThatNeverGetsFreeEndsTheWaitWithAReason()
    {
        var moves = Run(Started(), seconds: 60, learned: _ => false, free: _ => false);
        Assert.Equal(0, moves.Uses);
        Assert.Equal(ReadMove.GiveUp, moves.Last.Move);
        Assert.Equal(ReadFailure.Busy, moves.Last.Failure);
        Assert.True(moves.EndedAt <= BookReading.Patience.TotalSeconds + 0.2);
    }

    [Fact]
    public void AYesNoThatIsUpIsLeftAloneNothingIsUsedAndItEndsTheWait()
    {
        var r = Started();
        for (var t = 0.0; t < BookReading.OthersQuestion.TotalSeconds; t += 0.5)
            Assert.Equal(ReadMove.Wait, r.Next(At(t), learned: false, free: true, yesNoUp: true, inBags: 1).Move);
        var end = r.Next(At(BookReading.OthersQuestion.TotalSeconds + 0.1), learned: false, free: true, yesNoUp: true, inBags: 1);
        Assert.Equal(ReadMove.GiveUp, end.Move);
        Assert.Equal(ReadFailure.OthersQuestion, end.Failure);
    }

    [Fact]
    public void TheSecondTryThatWorksEndsInLearned()
    {
        // The first use is dropped; the second casts and teaches the book.
        double? secondUse = null;
        var moves = Run(Started(), seconds: 30, learned: t => secondUse is { } s && t > s + 2.6,
            free: t => secondUse is not { } s || t < s || t > s + 2.0, onUse: (n, t) => { if (n == 2) secondUse = t; },
            inBags: t => secondUse is { } s && t > s + 2.0 ? 0 : 1);
        Assert.Equal(2, moves.Uses);
        Assert.Equal(ReadMove.Learned, moves.Last.Move);
    }

    [Fact]
    public void TimeTheRunWasHeldDoesNotCountAgainstTheBook()
    {
        // A duty pop, a knockout or a zone change holds the run before it asks again: a gap between two asks is a pause.
        var r = Started();
        Assert.Equal(ReadMove.Wait, Busy(r, 0.1).Move);
        var after = Free(r, 60);
        Assert.Equal(ReadMove.Wait, after.Move);
        var use = Free(r, 60 + BookReading.FreeFor.TotalSeconds);
        Assert.Equal(ReadMove.Use, use.Move);
        Assert.Equal(1, use.Attempt);
    }

    [Fact]
    public void ABookThatLeftTheBagsIsNotUsedAgainTheRunWaitsForTheGameToCountIt()
    {
        var r = Started();
        Free(r, 0);
        Assert.Equal(ReadMove.Use, Free(r, 1).Move);
        r.Used(At(1), accepted: true, refusal: 0);
        // Gone from the bags, never counted as learned: no second use, and in the end it says so.
        var t = 1.1;
        ReadDecision d;
        do { d = Free(r, t, inBags: 0); t = Math.Round(t + 0.1, 1); }
        while (d.Move == ReadMove.Wait && t < 60);
        Assert.Equal(ReadMove.GiveUp, d.Move);
        Assert.Equal(ReadFailure.UsedNotLearned, d.Failure);
        Assert.True(t >= BookReading.Patience.TotalSeconds);
    }

    [Fact]
    public void ABookNotInTheBagsAndNotLearnedGivesUpAtOnce()
    {
        var r = Started(inBags: 0);
        var d = Free(r, 0, inBags: 0);
        Assert.Equal(ReadMove.GiveUp, d.Move);
        Assert.Equal(ReadFailure.NotInBags, d.Failure);
    }

    [Fact]
    public void NoUseGoesOutTooLateForItsCastAndAnswerToFitTheLimit()
    {
        var r = Started();
        var lastUse = BookReading.Patience - BookReading.CastAllowance - BookReading.Settle;
        for (var t = 0.0; t < lastUse.TotalSeconds; t = Math.Round(t + 0.1, 1)) Busy(r, t);
        Free(r, lastUse.TotalSeconds);
        var d = Free(r, lastUse.TotalSeconds + BookReading.FreeFor.TotalSeconds);
        Assert.Equal(ReadMove.GiveUp, d.Move);
        Assert.Equal(ReadFailure.Busy, d.Failure);
    }

    [Fact]
    public void ABookThatLeftTheBagsBeforeAPauseIsStillNotUsedAgainAfterIt()
    {
        var r = Started();
        Free(r, 0);
        Assert.Equal(ReadMove.Use, Free(r, 1).Move);
        r.Used(At(1), accepted: true, refusal: 0);
        Assert.Equal(ReadMove.Wait, Busy(r, 1.5, inBags: 0).Move);
        // Held for a while: the book starts afresh, but it is still gone from the bags and must not be used again.
        var t = 10.0;
        ReadDecision d;
        do { d = Free(r, t, inBags: 0); t = Math.Round(t + 0.1, 1); }
        while (d.Move == ReadMove.Wait && t < 80);
        Assert.Equal(ReadMove.GiveUp, d.Move);
        Assert.Equal(ReadFailure.UsedNotLearned, d.Failure);
        Assert.True(t >= 10 + BookReading.Patience.TotalSeconds);
    }

    [Fact]
    public void AUseStillGoesOutJustBeforeTheCutoff()
    {
        var r = Started();
        for (var t = 0.0; t < 23.9; t = Math.Round(t + 0.1, 1)) Busy(r, t);
        Assert.Equal(ReadMove.Wait, Free(r, 23.9).Move);
        Assert.Equal(ReadMove.Use, Free(r, 24.4).Move);
    }

    [Fact]
    public void TheLimitDoesNotCutThroughACastUnderWay()
    {
        var r = Started();
        for (var t = 0.0; t < 20; t = Math.Round(t + 0.1, 1)) Busy(r, t);
        Free(r, 20);
        Assert.Equal(ReadMove.Use, Free(r, 21).Move);
        r.Used(At(21), accepted: true, refusal: 0);
        // The cast starts late and runs past the limit: the run waits for it.
        for (var t = 21.1; t < 32; t = Math.Round(t + 0.1, 1)) Assert.Equal(ReadMove.Wait, Busy(r, t).Move);
        Assert.Equal(ReadMove.Learned, r.Next(At(32.5), learned: true, free: true, yesNoUp: false, inBags: 0).Move);
    }

    [Fact]
    public void ACastThatNeverEndsStillEndsTheWait()
    {
        var r = Started();
        Free(r, 0);
        Assert.Equal(ReadMove.Use, Free(r, 1).Move);
        r.Used(At(1), accepted: true, refusal: 0);
        var t = 1.1;
        ReadDecision d;
        do { d = Busy(r, t); t = Math.Round(t + 0.1, 1); }
        while (d.Move == ReadMove.Wait && t < 120);
        Assert.Equal(ReadMove.GiveUp, d.Move);
        Assert.True(t <= (BookReading.Patience + BookReading.CastGrace).TotalSeconds + 0.3);
    }

    private sealed record RunResult(int Uses, ReadDecision Last, double EndedAt);

    /// <summary>Ticks every tenth of a second until the reading ends (learned or given up) or the time runs out; every use is accepted.</summary>
    private static RunResult Run(BookReading r, double seconds, Func<double, bool> learned, Func<double, bool> free,
        Action<int, double>? onUse = null, Func<double, int>? inBags = null)
    {
        var uses = 0;
        var last = new ReadDecision(ReadMove.Wait);
        var t = 0.0;
        for (; t <= seconds; t = Math.Round(t + 0.1, 1))
        {
            last = r.Next(At(t), learned(t), free(t), yesNoUp: false, inBags?.Invoke(t) ?? 1);
            if (last.Move is ReadMove.Learned or ReadMove.GiveUp) break;
            if (last.Move != ReadMove.Use) continue;
            uses++;
            onUse?.Invoke(uses, t);
            r.Used(At(t), accepted: true, refusal: 0);
        }
        return new RunResult(uses, last, t);
    }
}
