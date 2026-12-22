using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The stuck guard: no headway for a while means one step aside and a new path, then giving up with the reason (a snag
/// well further on gets a step aside of its own, a few in all); a way the map calls open but that doesn't let the
/// character through is named a closed gate; being steered somewhere else by something else stops at once.
/// </summary>
public class NavMoveStuckGuardTests
{
    private const float Frame = 0.05f;

    /// <summary>Runs frames of <paramref name="seconds"/>, the way left and the position given by the time.</summary>
    private static StuckVerdict Run(StuckGuard g, ref double t, double seconds, Func<double, float> remaining, Func<double, Vector3>? at = null,
        float? heading = 0f, bool open = false)
    {
        var verdict = StuckVerdict.Fine;
        for (var end = t + seconds; t < end; t += Frame)
        {
            verdict = g.Check(t, remaining(t), at?.Invoke(t) ?? Vector3.Zero, heading, open);
            if (verdict != StuckVerdict.Fine) return verdict;
        }
        return verdict;
    }

    [Fact]
    public void SteadyHeadwayIsFine()
    {
        var g = new StuckGuard(StuckLimits.OnFoot);
        double t = 0;
        // 6 yalms a second along +Z, the heading +Z.
        Assert.Equal(StuckVerdict.Fine, Run(g, ref t, 30, s => 500 - 6 * (float)s, s => new Vector3(0, 0, 6 * (float)s)));
    }

    [Fact]
    public void NoHeadwayFirstStepsAsideThenGivesUp()
    {
        var g = new StuckGuard(StuckLimits.OnFoot);
        double t = 0;
        Assert.Equal(StuckVerdict.StepAside, Run(g, ref t, 10, _ => 40));
        Assert.True(t >= StuckLimits.OnFoot.Window.TotalSeconds - Frame, $"judged stuck after {t:0.00} s");
        g.Recovered(t);
        Assert.Equal(StuckVerdict.Fail, Run(g, ref t, 10, _ => 40));
        Assert.Equal(StuckCause.NoHeadway, g.Cause);
    }

    [Fact]
    public void ABlockSeenAtOnceUsesTheSameRecoveriesWithoutTheWait()
    {
        var g = new StuckGuard(StuckLimits.OnFoot);
        double t = 0;
        Assert.Equal(StuckVerdict.Fine, WalkOn(g, ref t, 400, 5));
        Assert.Equal(StuckVerdict.StepAside, g.Blocked(t, openAhead: false));
        g.Recovered(t);
        // Fifteen yalms on: not enough for another one.
        Assert.Equal(StuckVerdict.Fine, WalkOn(g, ref t, 395, 15));
        Assert.Equal(StuckVerdict.Fail, g.Blocked(t, openAhead: false));
        Assert.Equal(StuckCause.NoHeadway, g.Cause);
        Assert.Equal(1, g.Recoveries);
    }

    [Fact]
    public void TheFirstTwoPushesTowardsAnEdgeDontUseUpTheRecovery()
    {
        // Three crates on a cliff path, five yalms apart: a step away from each, and the fourth ends it.
        var g = new StuckGuard(StuckLimits.OnFoot);
        double t = 0;
        for (var crate = 0; crate < 3; crate++)
        {
            Assert.Equal(StuckVerdict.Fine, WalkOn(g, ref t, 400 - 5 * crate, 5));
            Assert.Equal(StuckVerdict.StepAside, g.Pushed(t, openAhead: false));
            g.Recovered(t);
        }
        Assert.Equal(1, g.Recoveries);
        Assert.Equal(StuckVerdict.Fine, WalkOn(g, ref t, 385, 5));
        Assert.Equal(StuckVerdict.Fail, g.Pushed(t, openAhead: false));
        Assert.Equal(StuckCause.NoHeadway, g.Cause);
    }

    /// <summary>Walks on at 6 yalms a second from <paramref name="left"/> yalms to go, for <paramref name="yalms"/> of them.</summary>
    private static StuckVerdict WalkOn(StuckGuard g, ref double t, float left, float yalms)
    {
        var from = t;
        return Run(g, ref t, yalms / 6, s => left - 6 * (float)(s - from));
    }

    [Fact]
    public void ASnagFarFromTheLastOneGetsAStepAsideOfItsOwn()
    {
        var g = new StuckGuard(StuckLimits.OnFoot);
        double t = 0;
        Assert.Equal(StuckVerdict.StepAside, Run(g, ref t, 10, _ => 400));
        g.Recovered(t);
        // Forty yalms on, with a pause (a sharp corner, a talk) half way: a pause doesn't undo the headway made.
        Assert.Equal(StuckVerdict.Fine, WalkOn(g, ref t, 400, 20));
        g.Hold(t);
        Assert.Equal(StuckVerdict.Fine, WalkOn(g, ref t, 380, 20));
        Assert.Equal(StuckVerdict.StepAside, Run(g, ref t, 10, _ => 360));
        g.Recovered(t);
        // Stuck again right there: that step aside didn't help.
        Assert.Equal(StuckVerdict.Fail, Run(g, ref t, 10, _ => 360));
        Assert.Equal(StuckCause.NoHeadway, g.Cause);
    }

    [Fact]
    public void ASnagAFewYalmsAfterAStepAsideGivesUp()
    {
        var g = new StuckGuard(StuckLimits.OnFoot);
        double t = 0;
        Assert.Equal(StuckVerdict.StepAside, Run(g, ref t, 10, _ => 400));
        g.Recovered(t);
        Assert.Equal(StuckVerdict.Fine, WalkOn(g, ref t, 400, 20));
        Assert.Equal(StuckVerdict.Fail, Run(g, ref t, 10, _ => 380));
    }

    [Fact]
    public void LongWaysThatKeepEndingAtABlockedPlaceAreGivenUpInTheEnd()
    {
        var g = new StuckGuard(StuckLimits.OnFoot);
        double t = 0;
        var asides = 0;
        // Every new way leads forty yalms round, back to the same closed gate a hundred yalms from the goal.
        while (Run(g, ref t, 10, _ => 100) == StuckVerdict.StepAside && asides < 20)
        {
            asides++;
            g.Recovered(t);
            Assert.Equal(StuckVerdict.Fine, WalkOn(g, ref t, 140, 40));
        }
        Assert.Equal(3, asides);
        Assert.Equal(StuckCause.NoHeadway, g.Cause);
    }

    [Fact]
    public void RockingBackAndForthIsNoHeadway()
    {
        var g = new StuckGuard(StuckLimits.OnFoot);
        double t = 0;
        Assert.Equal(StuckVerdict.StepAside, Run(g, ref t, 10, s => 40 - 0.6f * MathF.Abs(MathF.Sin((float)s * 3))));
    }

    [Fact]
    public void BlockedWhereTheMapSaysOpenIsAClosedGate()
    {
        var g = new StuckGuard(StuckLimits.OnFoot);
        double t = 0;
        Assert.Equal(StuckVerdict.StepAside, Run(g, ref t, 10, _ => 40, open: true));
        g.Recovered(t);
        Assert.Equal(StuckVerdict.Fail, Run(g, ref t, 10, _ => 40, open: true));
        Assert.Equal(StuckCause.BlockedWhereOpen, g.Cause);
    }

    [Fact]
    public void HeldStepsAreNotJudged()
    {
        var g = new StuckGuard(StuckLimits.OnFoot);
        double t = 0;
        // Mounting, taking off: those steps have bounds of their own.
        for (; t < 20; t += Frame) g.Hold(t);
        Assert.Equal(StuckVerdict.Fine, Run(g, ref t, StuckLimits.OnFoot.Window.TotalSeconds * 0.8, _ => 40));
    }

    [Fact]
    public void MovingFastTheWrongWayForAWhileIsSomethingElseSteering()
    {
        var g = new StuckGuard(StuckLimits.OnFoot);
        double t = 0;
        // Steered along +Z, but going along +X at 6 yalms a second (and the way left even shrinks a little).
        Assert.Equal(StuckVerdict.Fail, Run(g, ref t, 5, s => 100 - 0.5f * (float)s, s => new Vector3(6 * (float)s, 0, 0), heading: 0f));
        Assert.Equal(StuckCause.SteeredElsewhere, g.Cause);
        Assert.True(t < 3, $"took {t:0.0} s to notice");
    }

    [Fact]
    public void AShortSwingRoundACornerIsNotSomethingElseSteering()
    {
        var g = new StuckGuard(StuckLimits.OnFoot);
        double t = 0;
        // Half a second the wrong way (the turn at a corner), then along the heading again.
        Vector3 At(double s) => s < 0.5 ? new Vector3(6 * (float)s, 0, 0) : new Vector3(3, 0, 6 * (float)(s - 0.5));
        Assert.Equal(StuckVerdict.Fine, Run(g, ref t, 8, s => 100 - 6 * (float)s, At, heading: 0f));
    }
}
