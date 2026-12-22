using System;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>Whether the ground falls away ahead, told by rays: a floor whose height is given by the way along +Z (a slope up stops a level ray), and a wall across it.</summary>
public class OpenDropTests
{
    private static bool Ahead(Func<float, float?> floor, float wallAt = float.MaxValue, float wallTop = 5, bool beyondTheMap = false)
        => OpenDrop.Ahead((from, way, length) => way.Y < 0
            ? floor(from.Z) is { } y && y <= from.Y && y >= from.Y - length
            : from.Z + way.Z * length >= wallAt && from.Y <= wallTop || floor(from.Z + way.Z * length) >= from.Y, Vector3.Zero, 0, beyondTheMap);

    [Theory]
    [InlineData(0.3f)]
    [InlineData(1.1f)]
    [InlineData(1.7f)]
    public void TheFloorEndingWithinAStrideOrTwoIsADrop(float edge)
    {
        Assert.True(Ahead(z => z <= edge ? 0 : null));
        Assert.True(Ahead(z => z <= edge ? 0 : -20));
        Assert.True(Ahead(z => z <= edge ? 0 : -4));
    }

    [Fact]
    public void BeyondTheMapOnlyTheBrinkItselfIsADrop()
    {
        Assert.True(Ahead(z => z <= 0.1f ? 0 : null, beyondTheMap: true));
        Assert.False(Ahead(z => z <= 0.3f ? 0 : null, beyondTheMap: true));
        Assert.False(Ahead(z => z <= 0.1f ? 0 : null, wallAt: 0.15f, beyondTheMap: true));
    }

    [Fact]
    public void AFloorThatGoesOnIsNone()
    {
        Assert.False(Ahead(_ => 0));
        // A slope or stairs down as steep as anyone walks, one up, and a step down of a yalm.
        Assert.False(Ahead(z => -1.2f * z));
        Assert.False(Ahead(z => 0.8f * z));
        Assert.False(Ahead(z => z <= 0.5f ? 0 : -1));
        Assert.False(Ahead(z => z <= 2.5f ? 0 : -20));
    }

    [Fact]
    public void AWallOrARailingBeforeTheDropKeepsTheCharacterFromIt()
    {
        Assert.False(Ahead(z => z <= 0.6f ? 0 : null, wallAt: 0.5f));
        Assert.False(Ahead(z => z <= 1.1f ? 0 : null, wallAt: 1, wallTop: 0.9f));
        // One across the gap, beyond the edge, doesn't.
        Assert.True(Ahead(z => z <= 0.3f ? 0 : null, wallAt: 1.5f));
    }
}
