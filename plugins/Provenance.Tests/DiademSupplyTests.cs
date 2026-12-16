using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class DiademSupplyTests
{
    private sealed class Trip : IDiademTrip
    {
        public bool Active { get; set; } = true;
        public string Status { get; set; } = "trip";
        public string? Failure { get; set; }
        public int Received { get; set; }
        public DateTime? PausedAt { get; private set; }
        public void OwnerWaiting(DateTime now) => PausedAt = now;
        public void Tick() => Active = false;
        public void Stop(bool now) => Active = !now;
    }

    [Theory]
    [InlineData(false, 7, 7)]
    [InlineData(true, 7, 10)]
    [InlineData(true, 10, 10)]
    [InlineData(true, 0, 0)]
    public void OnlyAnInspectedShortfallRoundsUpToAFullSet(bool inspected, int count, int expected)
        => Assert.Equal(expected, new DiademRequest(42, count, inspected).RawNeeded(5));

    [Fact]
    public void ABlockedOwnerPausesTheRequestedToolWithoutAdvancingTheTrip()
    {
        var trip = new Trip();
        var order = new DiademOrder(new(31769, 30, MainHand: 30302), trip);
        order.OwnerWaiting(DateTime.UnixEpoch);
        Assert.Equal(DateTime.UnixEpoch, trip.PausedAt);
        Assert.True(trip.Active);
        Assert.Equal(DiademResult.Working, order.Result);

        var ordinary = new Trip();
        new DiademOrder(new(42, 1), ordinary).OwnerWaiting(DateTime.UnixEpoch);
        Assert.Null(ordinary.PausedAt);
        Assert.True(ordinary.Active);
    }

    [Fact]
    public void TheOwnerSeesTheToolWaitAndItsFailureEvenWhileAScenePreventsTripTicks()
    {
        var trip = new Trip();
        var order = new DiademOrder(new(31769, 30, MainHand: 30302), trip);
        trip.Status = "A scene is in progress.";
        order.OwnerWaiting(DateTime.UnixEpoch);
        Assert.Equal(trip.Status, order.Status);
        Assert.True(trip.Active);

        trip.Active = false;
        trip.Failure = "The scene blocked the tool change.";
        order.OwnerWaiting(DateTime.UnixEpoch.AddMinutes(2));
        Assert.Equal(DiademResult.Unavailable, order.Result);
        Assert.Equal(trip.Failure, order.Status);
    }

    [Fact]
    public void SuccessRequiresTheRequestedGainAndACompletedTrip()
    {
        var trip = new Trip { Received = 10 };
        var order = new DiademOrder(new(42, 7, true), trip);
        Assert.Equal(DiademResult.Working, order.Result);
        order.Tick();
        Assert.Equal(DiademResult.Done, order.Result);
        var shortTrip = new DiademOrder(new(42, 12), new Trip { Received = 11 });
        shortTrip.Tick();
        Assert.Equal(DiademResult.Unavailable, shortTrip.Result);
        Assert.Contains("11", shortTrip.Status);
    }

    [Fact]
    public void ARefusalOrInterruptionCannotBecomeSuccess()
    {
        var failed = new DiademOrder(new(42, 1), new Trip { Failure = "No gearset" });
        failed.Tick();
        Assert.Equal(DiademResult.Unavailable, failed.Result);
        Assert.Equal("No gearset", failed.Status);
        var stopped = new DiademOrder(new(42, 1), new Trip { Received = 3 });
        stopped.Stop();
        Assert.Equal(DiademResult.Working, stopped.Result);
        stopped.Tick();
        Assert.Equal(DiademResult.Interrupted, stopped.Result);
        stopped.Tick();
        Assert.Equal(DiademResult.Interrupted, stopped.Result);
    }
}
