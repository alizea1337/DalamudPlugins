using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>Turning towards where the path goes: gradually, the short way round, never in one snap.</summary>
public class NavMoveSteeringTests
{
    private static float Deg(float d) => d * MathF.PI / 180f;

    [Fact]
    public void HeadingOfADirectionFollowsTheGamesRotation()
    {
        // The game's rotation: 0 faces +Z (south), a quarter turn faces +X.
        Assert.Equal(0f, Heading.Of(new Vector3(0, 0, 1)), 4);
        Assert.Equal(MathF.PI / 2, Heading.Of(new Vector3(1, 0, 0)), 4);
        Assert.Equal(Deg(45), Heading.Pitch(new Vector3(1, 1, 0)), 4);
    }

    [Fact]
    public void InputIsTheHeadingSeenFromTheReference()
    {
        // Straight ahead is all forward; a quarter turn towards +X from facing +Z is all "left" in the game's input.
        var (left, forward) = Heading.Input(desired: 0f, reference: 0f);
        Assert.Equal(0f, left, 4);
        Assert.Equal(1f, forward, 4);
        (left, forward) = Heading.Input(desired: MathF.PI / 2, reference: 0f);
        Assert.Equal(1f, left, 4);
        Assert.Equal(0f, forward, 4);
    }

    [Fact]
    public void TurnsTheShortWayRoundAcrossTheBackOfTheCircle()
    {
        var s = new Steering(SteerLimits.OnFoot, seed: 1, wobble: false);
        s.Reset(Deg(170));
        var (h, _) = s.Step(Deg(-170), 0, 0.016f);
        // From 170 towards -170 is 20 degrees through 180, not 340 the other way.
        Assert.True(Heading.Wrap(h - Deg(170)) > 0, $"turned the long way: {h}");
    }

    [Fact]
    public void NeverSnapsRoundEvenForAFullAboutTurn()
    {
        var s = new Steering(SteerLimits.OnFoot, seed: 1, wobble: false);
        s.Reset(0);
        var before = 0f;
        for (var i = 0; i < 10; i++)
        {
            var (h, _) = s.Step(MathF.PI, 0, 0.016f);
            var turned = MathF.Abs(Heading.Wrap(h - before));
            Assert.True(turned <= SteerLimits.OnFoot.MaxTurn * 0.016f + 1e-4f, $"step {i} turned {turned} rad");
            before = h;
        }
        Assert.True(MathF.Abs(Heading.Wrap(before)) < MathF.PI * 0.9f, "an about-turn took a tenth of a second or less");
    }

    [Fact]
    public void SettlesOnTheHeadingWithoutOvershooting()
    {
        var s = new Steering(SteerLimits.OnFoot, seed: 1, wobble: false);
        s.Reset(0);
        var h = 0f;
        for (var i = 0; i < 200; i++)
        {
            (h, _) = s.Step(Deg(90), 0, 0.016f);
            Assert.True(h <= Deg(90) + 1e-4f, $"overshot at step {i}: {h}");
        }
        Assert.Equal(Deg(90), h, 3);
    }

    [Fact]
    public void ASlowFrameTurnsNoFurtherThanItsTimeAllows()
    {
        var s = new Steering(SteerLimits.OnFoot, seed: 1, wobble: false);
        s.Reset(0);
        var (h, _) = s.Step(MathF.PI * 0.99f, 0, 0.5f);
        // Half a second at the cap at most; frames longer than a fifth of a second count as a fifth.
        Assert.True(h <= SteerLimits.OnFoot.MaxTurn * 0.2f + 1e-4f, $"turned {h}");
    }

    [Fact]
    public void PitchChangesGraduallyToo()
    {
        var s = new Steering(SteerLimits.Flying, seed: 1, wobble: false);
        s.Reset(0);
        var (_, p) = s.Step(0, Deg(-80), 0.016f);
        Assert.True(p < 0 && p > Deg(-10), $"pitch snapped to {p}");
    }

    [Fact]
    public void TheWobbleIsSmallAndNotAlwaysTheSame()
    {
        var s = new Steering(SteerLimits.OnFoot, seed: 7, wobble: true);
        s.Reset(0);
        float min = 0, max = 0;
        for (var i = 0; i < 2000; i++)
        {
            var (h, _) = s.Step(0, 0, 0.016f);
            min = MathF.Min(min, h);
            max = MathF.Max(max, h);
        }
        Assert.True(max - min > Deg(0.5f), "no variation at all");
        Assert.True(max <= SteerLimits.OnFoot.Wobble + 1e-4f && min >= -SteerLimits.OnFoot.Wobble - 1e-4f, $"wobble {min}..{max}");
    }

    /// <summary>
    /// The turn rate the corner arcs are sized by is one the steering really keeps up: turning steadily at it, the heading
    /// lags the wanted one by no more than the arcs allow (on the ground under one arc chord's 15 degrees; in the air under
    /// the 12 degrees at which a flight corner counts as gentle), so the sustained rates and the gains can't drift apart.
    /// </summary>
    [Theory]
    [InlineData(false, 15f)]
    [InlineData(true, 12f)]
    public void TheSustainedTurnRateIsOneTheSteeringKeepsUpWithASmallLag(bool flying, float mostLagDegrees)
    {
        var limits = flying ? SteerLimits.Flying : SteerLimits.OnFoot;
        var s = new Steering(limits, seed: 1, wobble: false);
        s.Reset(0);
        var wanted = 0f;
        var lag = 0f;
        for (var i = 0; i < 300; i++)
        {
            wanted += limits.Sustained / 60f;
            var (h, _) = s.Step(wanted, 0, 1 / 60f);
            if (i > 120) lag = MathF.Max(lag, MathF.Abs(Heading.Wrap(wanted - h)));
        }
        Assert.True(lag <= Deg(mostLagDegrees), $"lags {lag * 180 / MathF.PI:0.0} degrees");
        Assert.True(lag > 0, "no lag at all: the turn wasn't steered");
    }
}
