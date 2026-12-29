using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>A flight's line made calmer and kept off what hangs over it, never through anything.</summary>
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

    [Fact]
    public void ALineRoundNothingIsPulledStraight()
        => Assert.Equal([new(0, 10, 0), new(0, 10, 100)],
            AirLine.Straighten([new(0, 10, 0), new(4, 11, 20), new(6, 10, 50), new(2, 12, 80), new(0, 10, 100)], (_, _) => true));

    [Fact]
    public void ALineRoundABlockIsShorterTurnsLessAndKeepsMoreRoomThanTheMapAsksFor()
    {
        // The map's own bound round a block 20 wide lies at 10; the line found goes wide of it in steps.
        static bool Free(Vector3 a, Vector3 b) => Enumerable.Range(0, 201).Select(k => Vector3.Lerp(a, b, k / 200f)).All(p => p.Z is < 40 or > 60 || MathF.Abs(p.X) >= 10);
        Vector3[] found = [new(0, 10, 0), new(6, 10, 20), new(14, 10, 34), new(16, 10, 50), new(14, 10, 66), new(6, 10, 80), new(0, 10, 100)];
        var line = AirLine.Straighten(found, Free);
        Assert.InRange(line.Count, 3, 4);
        Assert.True(Length(line) < Length(found) - 1);
        Assert.True(Turning(line) < 0.8f * Turning(found));
        for (var i = 1; i < line.Count; i++) Assert.True(Free(line[i - 1], line[i]));
        // At the block's own corners: 0.75 beside the bound (a hair less where the line crosses it at a slant).
        Assert.All(line.Skip(1).SkipLast(1), p => Assert.True(p.X >= 10.5f, $"{p}"));
        Assert.Equal((found[0], found[^1]), (line[0], line[^1]));
    }

    [Fact]
    public void ALineStaysAsFoundWhereNothingElseIsFreeOrTheMountCouldNotSetOffThatWay()
    {
        Vector3[] found = [new(0, 10, 0), new(0, 20, 1), new(0, 20, 60)];
        Assert.Same(found, AirLine.Straighten(found, (a, b) => found.Contains(a) && found.Contains(b) && a != found[0]));
        Assert.Same(found, AirLine.Straighten(found, (_, _) => true, _ => false));
    }

    private static float Length(IReadOnlyList<Vector3> line) => line.Zip(line.Skip(1), Vector3.Distance).Sum();

    private static float Turning(IReadOnlyList<Vector3> line)
        => Enumerable.Range(1, line.Count - 2).Sum(i => MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(line[i] - line[i - 1]), Vector3.Normalize(line[i + 1] - line[i])), -1, 1)));

    /// <summary>
    /// Open ground with something solid close beside the character, so the free air nearest them lies <see cref="Aside"/>; straight over them
    /// it is free from <see cref="FreeFrom"/> up. The flight found goes to its goal over needless corners.
    /// </summary>
    private sealed class BesideARock : ITripMaps
    {
        public static readonly Vector3 Aside = new(2, 1, 0);
        public float FreeFrom = 3;
        public Func<Vector3, float?> Ground = _ => 0;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, new GroundPath(PathEnd.Complete, [from, to], polygons: 2)));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);
        public float FreeAcross = 100;
        private bool Free(Vector3 p) => p.Y >= 1 && MathF.Abs(p.X) < FreeAcross && (p.Z > 5 || p.Y >= FreeFrom || p == Aside);
        public Vector3? Lift(Vector3 point, AirMode mode) => Free(point) ? point : Aside;
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => Lift(point, mode);
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode)
            => new(AirEnd.Complete, AirReason.None, [.. new[] { from, new(6, 12, 40), new(-5, 14, 80), to }.Select(p => new AirPoint(p, AirMedium.Air))], 0, 3);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, Ground(point));
        public bool? SmallIsland(Vector3 point) => false;
        public bool AirTurnClear(Vector3 from, Vector3 to) => Free(from) && Free(to);
        public bool AirShortcutClear(Vector3 from, Vector3 to) => AirTurnClear(from, to);
    }

    private static IReadOnlyList<Vector3> Flight(ITripMaps maps)
        => TripPlanner.Plan(maps, new TripRequest(Vector3.Zero, new Vector3(0, 0, 120), 1f, MayFly: true, MayMount: true, Mounted: true, Flying: false, Diving: false),
            CancellationToken.None).GetAwaiter().GetResult().Legs[0].Points;

    [Fact]
    public void AFlightFromBesideARockGoesStraightUpAndStraightOn()
        => Assert.Equal([Vector3.Zero, new(0, 3, 0), new(0, 1, 120), new(0, TripPlanner.Hover, 120)], Flight(new BesideARock()));

    [Theory]
    [InlineData(9f, 0f)] // free only far up
    [InlineData(3f, 2.5f)] // something lies between that air and the ground they stand on
    public void ItSetsOffAsideWhereStraightUpWontDo(float freeFrom, float groundThere)
        => Assert.Equal(BesideARock.Aside, Flight(new BesideARock { FreeFrom = freeFrom, Ground = p => p is { X: 0, Z: 0 } ? groundThere : 0 })[1]);

    [Fact]
    public void ItSetsOffAsideWhereAMountCarriedAlongItsNoseWouldComeRoundIntoSomething()
        => Assert.Equal(BesideARock.Aside, Flight(new BesideARock { FreeAcross = 3 })[1]);

    [Fact]
    public void ACornerThatTurnsBackIsLeftOutWhereTheMapShowsFreeAirAndNoMore()
    {
        // Led to a landing just behind its end, a flight would go past it and come back.
        List<Vector3> past = [new(0, 5, 0), new(0, 5, 40), new(0, 5, 42), new(0.5f, 5, 40)];
        bool Narrow(Vector3 a, Vector3 b) => MathF.Abs(a.X) < 0.6f && MathF.Abs(b.X) < 0.6f;
        Assert.DoesNotContain(new Vector3(0, 5, 42), AirLine.Straighten(past, Narrow));
    }

    [Fact]
    public void OverAnEdgeToALandingRightBehindItAFlightDoesntComeBack()
    {
        // Free air ends at the height of the edge up to 39, and where the mount comes down behind it.
        List<Vector3> way = [new(0, 5, 0), new(0, 5, 40), new(0, 5, 42), new(0.5f, 4.9f, 40), new(0.5f, 2, 40)];
        bool OverTheEdge(Vector3 a, Vector3 b) => a.Y >= 5 && b.Y >= 5 || a.X == b.X && a.Z == b.Z || a.Z >= 41 && b.Y > 4.5f;
        Assert.Equal([new(0, 5, 0), new(0.5f, 5, 40), new(0.5f, 2, 40)], AirLine.Straighten(way, OverTheEdge));
    }
}
