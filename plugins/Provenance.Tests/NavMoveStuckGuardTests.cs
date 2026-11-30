using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The stuck guard: no headway for a while means one step aside and a new path, then giving up with the reason; a
/// way the map calls open but that doesn't let the character through is named a closed gate; being steered somewhere
/// else by something else stops at once.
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
