using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Modules.Deliveries.Logic;
using Xunit;

namespace Provenance.Tests;

public class DeliveryTourTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;
    private static readonly Vector3 Here = Vector3.Zero;
    private static readonly Vector3 Crystal = new(100, 0, 0);
    private static DeliveryEntry Entry(uint zone) => new([new TeleportOption(zone, "crystal", Crystal, 100)], 8);
    private static Task<IReadOnlyList<float?>?> Answer(params float?[] values)
        => Task.FromResult<IReadOnlyList<float?>?>(values);

    [Fact]
    public void KeepTheCurrentZoneFirstThenCompareWholeVisitsIncludingDirectedLegs()
    {
        DeliveryStop[] stops = [new(1, new(1, 0, 0)), new(2, new(2, 0, 0)), new(2, new(3, 0, 0)), new(3, new(4, 0, 0))];
        using var tour = new DeliveryTour(stops, 1, Here, Now, Entry, (stop, from, _) =>
        {
            Assert.Equal(stop.Zone == 1 ? Here : Crystal, from[0]);
            return stop.At.X switch
            {
                1 => Answer(60, 50),
                2 => Answer(1, 3),
                3 => Answer(2, 40),
                _ => Answer(4)
            };
        });
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(new[] { 0, 3, 2, 1 }, result.Order);
        Assert.Empty(result.Blocked);
    }

    [Fact]
    public void AnIndirectOrMissingMapIsUnknownAndOnlyAllBlockedApproachesWarn()
    {
        DeliveryStop[] stops = [new(2, Vector3.UnitX), new(3, Vector3.UnitY), new(4, Vector3.UnitZ)];
        using var tour = new DeliveryTour(stops, 1, Here, Now,
            zone => zone == 4 ? new DeliveryEntry([], 8) : Entry(zone),
            (stop, _, _) => stop.Zone == 2 ? Answer(float.PositiveInfinity) : Answer((float?)null));
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(new[] { 0 }, result.Blocked);
        Assert.Equal(new[] { 1, 2, 0 }, result.Order);
    }

    [Theory]
    [InlineData(12f, false)]
    [InlineData(float.PositiveInfinity, true)]
    public void SingleLocalClientMayStillBeReachedFromAnUnlockedCrystal(float fromCrystal, bool blocked)
    {
        using var tour = new DeliveryTour([new(1, Vector3.UnitX)], 1, Here, Now, Entry, (_, starts, _) =>
        {
            Assert.Equal(new[] { Here, Crystal }, starts);
            return Answer(float.PositiveInfinity, fromCrystal);
        });
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(blocked ? new[] { 0 } : Array.Empty<int>(), result.Blocked);
        Assert.Equal(new[] { 0 }, result.Order);
    }

    [Fact]
    public void ASharedTimeoutNeverHoldsTheTourOrCallsAMissingAnswerBlocked()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<float?>?>();
        CancellationToken token = default;
        using var tour = new DeliveryTour([new(2, Vector3.UnitX), new(3, Vector3.UnitY)], 1, Here, Now, Entry,
            (_, _, cancel) => { token = cancel; return pending.Task; });
        Assert.False(tour.TryFinish(Now, out _));
        Assert.True(tour.TryFinish(Now.AddSeconds(2), out var result));
        Assert.Equal(new[] { 0, 1 }, result.Order);
        Assert.Empty(result.Blocked);
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public void TitlePrioritySurvivesEvenWhenTheSecondClientIsCloser()
    {
        DeliveryStop[] stops = [new(2, Vector3.UnitX), new(1, Vector3.UnitZ)];
        using var tour = new DeliveryTour(stops, 1, Here, Now, Entry,
            (stop, _, _) => stop.Zone == 2 ? Answer(80) : Answer(1, 2), keepPriority: true);
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(new[] { 0, 1 }, result.Order);
    }

    [Fact]
    public void CompareTheActualCrystalChoiceIncludingTheCheaperWithinFiveSecondsRule()
    {
        DeliveryStop[] stops = [new(2, Vector3.UnitX), new(3, Vector3.UnitZ)];
        using var tour = new DeliveryTour(stops, 1, Here, Now,
            zone => new DeliveryEntry([new(1, "near", Crystal, 900), new(2, "cheap", Crystal * 2, 20)], 8),
            (stop, _, _) => stop.Zone == 2 ? Answer(1, 6) : Answer(float.PositiveInfinity, 4));
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(new[] { 1, 0 }, result.Order);
        Assert.Empty(result.Blocked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADisconnectedPairCannotReachItselfButAnUnknownEntryStaysPossible(bool unknown)
    {
        DeliveryStop[] stops = [new(2, Vector3.UnitX), new(2, Vector3.UnitY)];
        using var tour = new DeliveryTour(stops, 1, Here, Now, Entry, (stop, _, _) =>
            Answer(unknown && stop.At == Vector3.UnitY ? null : float.PositiveInfinity, 5));
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(unknown ? Array.Empty<int>() : new[] { 0, 1 }, result.Blocked);
    }
}
