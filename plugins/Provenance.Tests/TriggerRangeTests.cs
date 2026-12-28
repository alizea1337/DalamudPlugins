using System;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>Zone exits and map ranges, as turned boxes: which way enters one is only written to the log.</summary>
public class TriggerRangeTests
{
    /// <summary>20 yalms wide, 10 high and 2 deep, turned by an eighth of a circle about its middle at (100, 5, 50).</summary>
    private static readonly TriggerRange Turned = new(PieceShape.Box,
        Matrix4x4.CreateScale(10, 5, 1) * Matrix4x4.CreateRotationY(MathF.PI / 4) * Matrix4x4.CreateTranslation(100, 5, 50));

    [Fact]
    public void ATurnedBoxHoldsWhatLiesInItAndNotTheCornersOfTheBoxAroundIt()
    {
        // About its upright axis the wide side comes to run along (1, 0, -1).
        Assert.True(Turned.Contains(new Vector3(106, 5, 44)));
        Assert.False(Turned.Contains(new Vector3(106, 5, 56)));
        Assert.False(Turned.Contains(new Vector3(106, 11, 44))); // above it
        Assert.Equal(new Vector3(20, 10, 2), Turned.Size, new Near());
        Assert.Equal(new Vector3(100, 5, 50), Turned.Middle);
    }

    [Fact]
    public void ALineThroughItIsSeenThoughBothItsEndsLieOutside()
    {
        Assert.True(Turned.Meets(new Vector3(80, 5, 30), new Vector3(120, 5, 70)));
        // Past its end, inside the straight box that would surround it.
        Assert.False(Turned.Meets(new Vector3(104, 5, 60), new Vector3(110, 5, 54)));
        // The same line high above it.
        Assert.False(Turned.Meets(new Vector3(80, 25, 30), new Vector3(120, 25, 70)));
        // It ends before it.
        Assert.False(Turned.Meets(new Vector3(80, 5, 30), new Vector3(90, 5, 40)));
    }

    [Fact]
    public void ARoundRangeIsRound()
    {
        var ball = new TriggerRange(PieceShape.Sphere, Matrix4x4.CreateScale(5));
        Assert.True(ball.Contains(new Vector3(3, 0, 3)));
        Assert.False(ball.Contains(new Vector3(4, 0, 4)));
        Assert.True(ball.Meets(new Vector3(-20, 4, 0), new Vector3(20, 4, 0)));
        Assert.False(ball.Meets(new Vector3(-20, 4, 4), new Vector3(20, 4, 4)));
        var drum = new TriggerRange(PieceShape.Cylinder, Matrix4x4.CreateScale(5));
        Assert.True(drum.Contains(new Vector3(3, 4.5f, 3)));
        Assert.False(drum.Contains(new Vector3(4, 0, 4)));
        // Over its top before it comes near the axis.
        Assert.False(drum.Meets(new Vector3(-20, 0, 0), new Vector3(0, 20, 0)));
    }

    [Fact]
    public void AWayIsAskedLegByLegForTheFirstExitItEnters()
    {
        var exit = new ZoneExit(1, 140, Turned, Active: true);
        TripLeg Walk(Vector3 a, Vector3 b) => new(LegKind.Walk, [a, b]);
        var before = Walk(new(80, 5, 30), new(90, 5, 40));
        var through = Walk(new(90, 5, 40), new(120, 5, 70));
        Assert.Equal((1, exit), ZoneExit.Entered([before, through], [exit]));
        Assert.Null(ZoneExit.Entered([before], [exit]));
        // One that is off lets everyone through.
        Assert.Null(ZoneExit.Entered([before, through], [exit with { Active = false }]));
        // A lift's two ends aren't a line anyone moves along.
        Assert.Null(ZoneExit.Entered([new TripLeg(LegKind.Link, [new(90, 5, 40), new(120, 5, 70)])], [exit]));
    }

    private sealed class Near : System.Collections.Generic.IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-3f;
        public int GetHashCode(Vector3 v) => 0;
    }
}
