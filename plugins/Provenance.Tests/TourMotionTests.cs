using System;
using Provenance.Core.Logic.Tour;
using Xunit;

namespace Provenance.Tests;

public class TourMotionTests
{
    [Fact]
    public void PhoenixCrossesBothSidesThenLandsOnceAboveTheGoldLetter()
    {
        var left = false;
        var right = false;
        var previous = WelcomeFlight.At(0, false);
        for (var frame = 1; frame <= 480; ++frame)
        {
            var t = frame / 60.0;
            var pose = WelcomeFlight.At(t, false);
            Assert.InRange(pose.X, -.48f, .48f);
            Assert.InRange(pose.Y, -.36f, .2f);
            Assert.InRange(Math.Abs(pose.X - previous.X), 0f, .025f);
            Assert.InRange(pose.Logo, previous.Logo, 1f);
            Assert.Equal(WelcomeFlight.At(9, false), WelcomeFlight.At(t, true));
            left |= pose.X < -.3f && pose.Bird > .5f;
            right |= pose.X > .3f && pose.Bird > .5f;
            previous = pose;
        }
        Assert.True(left && right);
        Assert.True(WelcomeFlight.At(4, false).Bird > .5f);
        Assert.Equal(0f, previous.Bird);
        Assert.Equal(1f, previous.Logo);
        Assert.Equal(0f, previous.X);
        Assert.True(previous.Y < 0);
    }

    [Fact]
    public void PhoenixLightRunsOnceAndStopsImmediatelyWithReducedMotion()
    {
        Assert.Equal((0f, 0f), TourMotion.Phoenix(0, false));
        var (trace, sparks) = TourMotion.Phoenix(.35, false);
        Assert.Equal(.5f, trace, 3);
        Assert.True(sparks > 0);
        Assert.Equal((1f, 0f), TourMotion.Phoenix(.35, true));
        Assert.Equal((1f, 0f), TourMotion.Phoenix(2, false));
        Assert.Equal((1f, 0f), TourMotion.Phoenix(300, false));
    }

    // ------------------------------------------------------------------ between steps

    [Fact]
    public void AStepComesInFromTheSideWhileFadingIn()
    {
        var start = TourMotion.StepEnter(0, reduceMotion: false);
        Assert.Equal(0f, start.Alpha);
        Assert.Equal(1f, start.Slide);
        var mid = TourMotion.StepEnter(TourMotion.StepSeconds / 2, false);
        Assert.InRange(mid.Alpha, 0.01f, 0.99f);
        Assert.InRange(mid.Slide, 0.01f, 0.99f);
        Assert.Equal((1f, 0f), TourMotion.StepEnter(TourMotion.StepSeconds, false));
    }

    [Fact]
    public void WithReduceMotionAStepOnlyFades()
    {
        for (var t = 0.0; t < 1; t += 0.05)
            Assert.Equal(0f, TourMotion.StepEnter(t, reduceMotion: true).Slide);
        Assert.InRange(TourMotion.StepEnter(0.05, true).Alpha, 0.01f, 0.99f);
        Assert.Equal(1f, TourMotion.StepEnter(1, true).Alpha);
    }

    // ------------------------------------------------------------------ the welcome

    [Fact]
    public void TheNameFadesAndScalesInThenSettles()
    {
        var start = TourMotion.Welcome(0, 0, reduceMotion: false);
        Assert.Equal(0f, start.Alpha);
        Assert.True(start.Scale < 1f);
        var end = TourMotion.Welcome(3, 0, false);
        Assert.Equal((1f, 0f, 1f), (end.Alpha, end.Rise, end.Scale));
    }

    [Fact]
    public void TheLinesBelowFollowOneAfterAnother()
    {
        // At any moment a later line is never further along than the one before it, and they do differ on the way.
        var differed = false;
        for (var t = 0.0; t <= 2.5; t += 0.05)
        {
            for (var i = 1; i < 4; i++)
            {
                var before = TourMotion.Welcome(t, i - 1, false).Alpha;
                var after = TourMotion.Welcome(t, i, false).Alpha;
                Assert.True(after <= before + 1e-4f, $"line {i} ahead of line {i - 1} at {t:0.00}s");
                differed |= before - after > 0.05f;
            }
        }
        Assert.True(differed);
        Assert.Equal(1f, TourMotion.Welcome(3, 3, false).Alpha);
    }

    [Fact]
    public void WithReduceMotionTheWelcomeOnlyFades()
    {
        for (var t = 0.0; t <= 2.5; t += 0.1)
            for (var i = 0; i < 4; i++)
            {
                var w = TourMotion.Welcome(t, i, reduceMotion: true);
                Assert.Equal(0f, w.Rise);
                Assert.Equal(1f, w.Scale);
            }
        Assert.Equal(1f, TourMotion.Welcome(3, 3, true).Alpha);
    }

    // ------------------------------------------------------------------ the tick and its burst

    [Fact]
    public void TheTickDrawsItselfFromNothingToWhole()
    {
        Assert.Equal(0f, TourMotion.Tick(0, false).Stroke);
        Assert.InRange(TourMotion.Tick(0.4, false).Stroke, 0.01f, 0.99f);
        Assert.Equal((1f, 1f), TourMotion.Tick(2, false));
    }

    [Fact]
    public void WithReduceMotionTheTickIsWholeAndFadesIn()
    {
        Assert.Equal(1f, TourMotion.Tick(0, true).Stroke);
        Assert.Equal(0f, TourMotion.Tick(0, true).Alpha);
        Assert.Equal((1f, 1f), TourMotion.Tick(2, true));
    }

    [Fact]
    public void TheBurstSpreadsAndIsGoneAfterASecondOrSo()
    {
        var early = TourMotion.Burst(0.5, false);
        var late = TourMotion.Burst(0.9, false);
        Assert.True(late.Spread > early.Spread);
        Assert.True(early.Alpha > 0f);
        Assert.Equal(0f, TourMotion.Burst(3, false).Alpha);
    }

    [Fact]
    public void WithReduceMotionTheBurstDoesntSpread()
    {
        for (var t = 0.0; t <= 3; t += 0.1) Assert.Equal(1f, TourMotion.Burst(t, true).Spread);
        Assert.True(TourMotion.Burst(0.6, true).Alpha > 0f);
        Assert.Equal(0f, TourMotion.Burst(3, true).Alpha);
    }

    // ------------------------------------------------------------------ the drifting light

    [Fact]
    public void TheLightStaysInsideTheWindowAndDriftsSlowly()
    {
        for (var i = 0; i < TourMotion.Motes; i++)
            for (var t = 0.0; t < 120; t += 0.7)
            {
                var a = TourMotion.Mote(i, t, false);
                var b = TourMotion.Mote(i, t + 1, false);
                Assert.InRange(a.X, 0f, 1f);
                Assert.InRange(a.Y, 0f, 1f);
                Assert.InRange(a.Alpha, 0f, 1f);
                var moved = MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
                Assert.True(moved < 0.06f, $"mote {i} jumped {moved:0.000} in a second at {t:0.0}s");
            }
    }

    [Fact]
    public void TheLightDoesMove()
    {
        var a = TourMotion.Mote(0, 0, false);
        var b = TourMotion.Mote(0, 10, false);
        Assert.NotEqual((a.X, a.Y), (b.X, b.Y));
    }

    [Fact]
    public void WithReduceMotionTheLightHoldsStill()
    {
        for (var i = 0; i < TourMotion.Motes; i++)
        {
            var a = TourMotion.Mote(i, 1, true);
            var b = TourMotion.Mote(i, 50, true);
            Assert.Equal((a.X, a.Y), (b.X, b.Y));
        }
    }
}
