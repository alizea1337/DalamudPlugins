using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class StandUpTests
{
    private static readonly DateTime Start = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    private static DateTime At(double seconds) => Start.AddSeconds(seconds);

    [Fact]
    public void AStandingCharacterIsNeverHeld()
    {
        var gate = new StandUpGate();
        for (var i = 0; i < 5; i++) Assert.Equal(StandStep.Go, gate.Next(At(i), working: true, seated: false, mayPress: true).Step);
    }

    [Fact]
    public void NothingIsPressedWhileNoRunWorks()
    {
        var gate = new StandUpGate();
        for (var i = 0; i < 20; i++) Assert.Equal(StandStep.Go, gate.Next(At(i), working: false, seated: true, mayPress: true).Step);
    }

    [Fact]
    public void ASeatedCharacterStandsUpFirstOnceThenTheRunGoesOnAfterASettle()
    {
        var gate = new StandUpGate();
        var first = gate.Next(At(0), working: true, seated: true, mayPress: true);
        Assert.Equal(StandStep.Press, first.Step);
        Assert.Equal(1, first.Attempt);
        // The stand-up animation: the run waits, nothing is pressed again.
        Assert.Equal(StandStep.Wait, gate.Next(At(0.5), working: true, seated: true, mayPress: true).Step);
        Assert.Equal(StandStep.Wait, gate.Next(At(1.2), working: true, seated: false, mayPress: true).Step);
        var go = gate.Next(At(1.2 + StandUpGate.Settle.TotalSeconds), working: true, seated: false, mayPress: true);
        Assert.Equal(StandStep.Go, go.Step);
        Assert.True(go.Stood);
        Assert.False(gate.Next(At(3), working: true, seated: false, mayPress: true).Stood);
    }

    [Fact]
    public void StillSeatedAfterTheFirstTryItTriesOnceMoreThenGivesUpWithAReason()
    {
        var gate = new StandUpGate();
        var presses = 0;
        StandDecision last = default;
        for (var t = 0.0; t < 30; t += 0.1)
        {
            last = gate.Next(At(t), working: true, seated: true, mayPress: true);
            if (last.Step == StandStep.Press) presses++;
            if (last.Step == StandStep.GiveUp) break;
        }
        Assert.Equal(StandUpGate.Tries, presses);
        Assert.Equal(2, StandUpGate.Tries);
        Assert.Equal(StandStep.GiveUp, last.Step);
        Assert.False(string.IsNullOrWhiteSpace(last.Reason));
    }

    [Fact]
    public void TheRetryComesOnlyAfterTheFirstTryHadItsTime()
    {
        var gate = new StandUpGate();
        Assert.Equal(StandStep.Press, gate.Next(At(0), true, true, true).Step);
        Assert.Equal(StandStep.Wait, gate.Next(At(StandUpGate.PerTry.TotalSeconds - 0.1), true, true, true).Step);
        var retry = gate.Next(At(StandUpGate.PerTry.TotalSeconds), true, true, true);
        Assert.Equal(StandStep.Press, retry.Step);
        Assert.Equal(2, retry.Attempt);
    }

    [Fact]
    public void AfterGivingUpTheRunIsNoLongerHeld()
    {
        var gate = new StandUpGate();
        var t = 0.0;
        while (gate.Next(At(t), true, true, true).Step != StandStep.GiveUp) t += 0.1;
        // The give-up is said once; a run that still works isn't held for ever (the game's own refusals take it from there).
        Assert.Equal(StandStep.Go, gate.Next(At(t + 0.1), true, true, true).Step);
        Assert.Equal(StandStep.Go, gate.Next(At(t + 20), true, true, true).Step);
    }

    [Fact]
    public void WhileTheGameIsBusyItWaitsWithoutPressingButNotForEver()
    {
        var gate = new StandUpGate();
        StandDecision d = default;
        var t = 0.0;
        for (; t < 60; t += 0.1)
        {
            d = gate.Next(At(t), working: true, seated: true, mayPress: false);
            Assert.NotEqual(StandStep.Press, d.Step);
            if (d.Step != StandStep.Wait) break;
        }
        Assert.Equal(StandStep.GiveUp, d.Step);
        Assert.True(t <= StandUpGate.Limit.TotalSeconds + 0.2);
    }

    [Fact]
    public void ACharacterSeatedAgainLaterGetsAFreshTryAndRetry()
    {
        var gate = new StandUpGate();
        Assert.Equal(StandStep.Press, gate.Next(At(0), true, true, true).Step);
        gate.Next(At(1), true, false, true);
        Assert.Equal(StandStep.Go, gate.Next(At(2), true, false, true).Step);
        var again = gate.Next(At(100), true, true, true);
        Assert.Equal(StandStep.Press, again.Step);
        Assert.Equal(1, again.Attempt);
    }

    [Fact]
    public void AStopOfTheRunForgetsTheTries()
    {
        var gate = new StandUpGate();
        Assert.Equal(StandStep.Press, gate.Next(At(0), true, true, true).Step);
        Assert.Equal(StandStep.Go, gate.Next(At(1), false, true, true).Step);
        var restart = gate.Next(At(2), true, true, true);
        Assert.Equal(StandStep.Press, restart.Step);
        Assert.Equal(1, restart.Attempt);
    }
}
