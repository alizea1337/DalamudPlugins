using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>A flight's line kept off what hangs over it, never through anything.</summary>
public class NavAirLineTests
{
    private static readonly HashSet<int> Free = [];

    /// <summary>A lintel over the way between Z 20 and 24, whose free air ends at height 10.</summary>
    private static float? UnderALintel(Vector3 a, Vector3 b)
    {
        if (MathF.Max(a.Z, b.Z) < 20 || MathF.Min(a.Z, b.Z) > 24) return 50;
        var highest = MathF.Max(a.Y, b.Y);
        return highest > 10.001f ? null : 10 - highest;
    }

    [Fact]
    public void AFlightCloseUnderSomethingKeepsALittleLower()
    {
        Vector3[] points = [new(0, 20, 0), new(0, 10, 18), new(0, 10, 26), new(0, 20, 60)];
        var line = AirLine.UnderCeilings(points, Free, UnderALintel, (_, b) => b.Y > 5);
        Assert.InRange(line[1].Y, 9.2f, 9.4f);
        Assert.InRange(line[2].Y, 9.2f, 9.4f);
        Assert.Equal(points[0], line[0]);
        Assert.Equal(points[3], line[3]);
    }

    [Fact]
    public void WithSomethingCloseBelowItGoesOnlyAsLowAsThatAllows()
    {
        Vector3[] points = [new(0, 20, 0), new(0, 10, 18), new(0, 10, 26), new(0, 20, 60)];
        Assert.InRange(AirLine.UnderCeilings(points, Free, UnderALintel, (_, b) => b.Y > 9.5f)[1].Y, 9.6f, 9.7f);
        Assert.Same(points, AirLine.UnderCeilings(points, Free, UnderALintel, (_, b) => b.Y > 9.9f));
    }

    [Fact]
    public void WhereOnlyOneEndCanGoLowerThatOneDoes()
    {
        Vector3[] points = [new(0, 20, 0), new(0, 10, 18), new(0, 10, 26), new(0, 20, 60)];
        var line = AirLine.UnderCeilings(points, Free, (a, b) => MathF.Max(a.Z, b.Z) is > 20 and < 30 ? 0.1f : 50, (_, b) => b.Z != 18 || b.Y > 9.95f);
        Assert.Equal(points[1], line[1]);
        Assert.InRange(line[2].Y, 9.3f, 9.5f);
    }

    [Fact]
    public void InTheOpenAndAtFixedCornersNothingMoves()
    {
        Vector3[] points = [new(0, 20, 0), new(0, 10, 18), new(0, 10, 26), new(0, 20, 60)];
        Assert.Same(points, AirLine.UnderCeilings(points, Free, (_, _) => 40, (_, _) => true));
        Assert.Same(points, AirLine.UnderCeilings(points, Free, (_, _) => null, (_, _) => true));
        Assert.Same(points, AirLine.UnderCeilings(points, new HashSet<int> { 1, 2 }, UnderALintel, (_, _) => true));
    }
}
