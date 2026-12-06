using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class StandUpTests
{
    private static readonly DateTime Start = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    private static DateTime At(double seconds) => Start.AddSeconds(seconds);

    /// <summary>A run working, the character seated, and the run asking to stand (about to teleport, ride, talk, cast).</summary>
    private static readonly StandView Asking = new(Working: true, Seated: true, Asked: true);

    private static readonly StandView Seated = new(Working: true, Seated: true);

    private static readonly StandView Standing = new(Working: true, Seated: false);

    [Fact]
    public void AStandingCharacterIsNeverHeld()
    {
        var gate = new StandUpGate();
        for (var i = 0; i < 5; i++) Assert.Equal(StandStep.Go, gate.Next(At(i), Standing with { Asked = true }).Step);
    }

    [Fact]
    public void NothingIsPressedWhileNoRunWorks()
    {
        var gate = new StandUpGate();
        for (var i = 0; i < 20; i++) Assert.Equal(StandStep.Go, gate.Next(At(i), Asking with { Working = false }).Step);
    }

    [Fact]
    public void APlayerWhoSitsWhileTheRunOnlyWaitsStaysSeated()
    {
        // A dock wait, a voyage, a closed timed node: the run works, nothing it does needs standing.
        var gate = new StandUpGate();
        for (var t = 0.0; t < 120; t += 0.5) Assert.Equal(StandStep.Go, gate.Next(At(t), Seated).Step);
    }

    [Fact]
    public void TheRunAboutToActStandsTheCharacterUpFirstThenGoesOnAfterASettle()
    {
        var gate = new StandUpGate();
        Assert.Equal(StandStep.Go, gate.Next(At(0), Seated).Step);
        var first = gate.Next(At(1), Asking);
        Assert.Equal(StandStep.Press, first.Step);
        Assert.Equal(1, first.Attempt);
        // The stand-up animation: the run waits, nothing is pressed again (the ask itself isn't needed any more).
        Assert.Equal(StandStep.Wait, gate.Next(At(1.5), Seated).Step);
        Assert.Equal(StandStep.Wait, gate.Next(At(2.2), Standing).Step);
        var go = gate.Next(At(2.2 + StandUpGate.Settle.TotalSeconds), Standing);
        Assert.Equal(StandStep.Go, go.Step);
        Assert.True(go.Stood);
        Assert.False(gate.Next(At(4), Standing).Stood);
    }

    [Fact]
    public void AStartOrResumeWhileSeatedStandsUpWithoutAnAsk()
    {
        var gate = new StandUpGate();
        var d = gate.Next(At(0), Seated with { Started = true });
        Assert.Equal(StandStep.Press, d.Step);
        Assert.Equal(1, d.Attempt);
    }

    [Fact]
    public void StillSeatedAfterTheFirstTryItTriesOnceMoreThenGivesUp()
    {
        var gate = new StandUpGate();
        var presses = 0;
        StandDecision last = default;
        for (var t = 0.0; t < 30; t += 0.1)
        {
            last = gate.Next(At(t), t == 0 ? Asking : Seated);
            if (last.Step == StandStep.Press) presses++;
            if (last.Step == StandStep.GiveUp) break;
        }
        Assert.Equal(2, StandUpGate.Tries);
        Assert.Equal(StandUpGate.Tries, presses);
        Assert.Equal(StandStep.GiveUp, last.Step);
    }

    [Fact]
    public void TheRetryComesOnlyAfterTheFirstTryHadItsTime()
    {
        var gate = new StandUpGate();
        Assert.Equal(StandStep.Press, gate.Next(At(0), Asking).Step);
        Assert.Equal(StandStep.Wait, gate.Next(At(StandUpGate.PerTry.TotalSeconds - 0.1), Asking).Step);
        var retry = gate.Next(At(StandUpGate.PerTry.TotalSeconds), Asking);
        Assert.Equal(StandStep.Press, retry.Step);
        Assert.Equal(2, retry.Attempt);
    }

    [Fact]
    public void AfterGivingUpNothingIsPressedAgainWhileTheCharacterStaysSeated()
    {
        var gate = new StandUpGate();
        var t = 0.0;
        while (gate.Next(At(t), Asking).Step != StandStep.GiveUp) t += 0.1;
        // A run still asking (a pause that finishes something first) isn't held, and no third emote goes out.
        for (var later = t + 0.1; later < t + 60; later += 0.5)
            Assert.Equal(StandStep.Go, gate.Next(At(later), Asking).Step);
    }

    [Fact]
    public void ASeatWithoutAStandUpEmoteIsNeverCountedAsATry()
    {
        // The game shows "in that position" but no seat row: nothing would be sent, so nothing is counted.
        var gate = new StandUpGate();
        StandDecision d = default;
        var t = 0.0;
        for (; t < 60; t += 0.1)
        {
            d = gate.Next(At(t), Asking with { CanStand = false });
            Assert.NotEqual(StandStep.Press, d.Step);
            if (d.Step != StandStep.Wait) break;
        }
        Assert.Equal(StandStep.GiveUp, d.Step);
        Assert.Equal(0, d.Attempt);
        Assert.True(t >= StandUpGate.Limit.TotalSeconds - 0.2);
    }

    [Fact]
    public void WhileTheGameCantTakeItNothingIsPressedButNotForEver()
    {
        var gate = new StandUpGate();
        StandDecision d = default;
        var t = 0.0;
        for (; t < 60; t += 0.1)
        {
            d = gate.Next(At(t), Asking with { MayPress = false });
            Assert.NotEqual(StandStep.Press, d.Step);
            if (d.Step != StandStep.Wait) break;
        }
        Assert.Equal(StandStep.GiveUp, d.Step);
        Assert.True(t <= StandUpGate.Limit.TotalSeconds + 0.2);
    }

    [Fact]
    public void ALoadingScreenOrCutsceneDoesntCountTowardsTheLimitButTheOuterBoundHolds()
    {
        var gate = new StandUpGate();
        Assert.Equal(StandStep.Press, gate.Next(At(0), Asking).Step);
        // Busy for well past the limit: still waiting, no give-up, no press.
        for (var t = 0.1; t < StandUpGate.Limit.TotalSeconds * 2; t += 0.1)
        {
            var d = gate.Next(At(t), Seated with { Busy = true });
            Assert.Equal(StandStep.Wait, d.Step);
        }
        // Busy for ever: the outer bound gives up.
        StandDecision last = default;
        var at = StandUpGate.Limit.TotalSeconds * 2;
        for (; at < StandUpGate.OuterLimit.TotalSeconds + 5; at += 0.1)
        {
            last = gate.Next(At(at), Seated with { Busy = true });
            if (last.Step != StandStep.Wait) break;
        }
        Assert.Equal(StandStep.GiveUp, last.Step);
        Assert.True(at >= StandUpGate.OuterLimit.TotalSeconds - 0.2);
    }

    [Fact]
    public void TheRunsOwnSeatIsLeftAlone()
    {
        // A quest step that has the character /sit: asks while that step holds the pose don't undo it.
        var gate = new StandUpGate();
        for (var t = 0.0; t < 30; t += 0.5)
            Assert.Equal(StandStep.Go, gate.Next(At(t), Asking with { OwnPose = true }).Step);
        Assert.Equal(StandStep.Press, gate.Next(At(31), Asking).Step);
    }

    [Fact]
    public void ACharacterSeatedAgainLaterGetsAFreshTryAndRetry()
    {
        var gate = new StandUpGate();
        Assert.Equal(StandStep.Press, gate.Next(At(0), Asking).Step);
        gate.Next(At(1), Standing);
        Assert.Equal(StandStep.Go, gate.Next(At(2), Standing).Step);
        Assert.Equal(StandStep.Go, gate.Next(At(50), Seated).Step);
        var again = gate.Next(At(100), Asking);
        Assert.Equal(StandStep.Press, again.Step);
        Assert.Equal(1, again.Attempt);
    }

    [Fact]
    public void AStopOfTheRunForgetsTheTries()
    {
        var gate = new StandUpGate();
        Assert.Equal(StandStep.Press, gate.Next(At(0), Asking).Step);
        Assert.Equal(StandStep.Go, gate.Next(At(1), Asking with { Working = false }).Step);
        var restart = gate.Next(At(2), Asking);
        Assert.Equal(StandStep.Press, restart.Step);
        Assert.Equal(1, restart.Attempt);
    }

    [Theory]
    [InlineData(true, false, false, false, false, true)]
    [InlineData(false, true, false, false, false, true)]
    [InlineData(false, false, false, false, false, false)]
    // Sitting with the rod out, on a node or at the crafting log isn't a seat to stand up from.
    [InlineData(true, true, true, false, false, false)]
    [InlineData(true, true, false, true, false, false)]
    [InlineData(true, true, false, false, true, false)]
    public void ASeatCountsOnlyOutsideFishingGatheringAndCrafting(bool inPositionMode, bool inThatPosition, bool fishing, bool gathering, bool crafting, bool seated)
        => Assert.Equal(seated, StandUpGate.SeatCounts(inPositionMode, inThatPosition, fishing, gathering, crafting));
}
