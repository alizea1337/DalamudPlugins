using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class NavPlotGateTests
{
    private static readonly GroundLink Gate = new(new(0, 0, -2), new(0, 0, 2), LinkKind.Door, true, 37);

    private static Trip AtGate()
    {
        var trip = new Trip(new TripRequest(Gate.From, Gate.To, 1, false, false, false, false, false), 7, null);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Crossing, [Gate.From, Gate.To], Crossing: Gate)], false, "", null), 0);
        return trip;
    }

    private static TripSense Feet(double time, Vector3 at, bool? open)
        => new(time, at, 0, false, false, false, false, DoorOpen: open);

    [Fact]
    public void MovementThroughTheGateRequiresItsOpenStateOnEachFrame()
    {
        var trip = AtGate();
        Assert.Equal(Gate.Id, trip.WaitingDoor);
        Assert.False(trip.Tick(Feet(0, Gate.From, null)).Move);
        Assert.False(trip.Tick(Feet(1, Gate.From, false)).Move);
        var crossing = trip.Tick(Feet(2, Gate.From, true));
        Assert.True(crossing.Move);
        Assert.Equal(TripPress.None, crossing.Press);
        Assert.False(trip.Tick(Feet(3, Vector3.Zero, false)).Move);
        trip.Tick(Feet(4, Gate.To, true));
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Fact]
    public void TheWaitForTheGateIsMeasuredOnceTheCharacterIsThrough()
    {
        var trip = AtGate();
        // Frame by frame (a stall between frames spoils a sample): closed for 1.5 s, then open, then through.
        var t = 0.0;
        for (; t < 1.5 - 1e-9; t += 1 / 30.0) trip.Tick(Feet(t, Gate.From, false));
        trip.Tick(Feet(1.5, Gate.From, true));
        for (t = 1.5 + 1 / 30.0; t < 2 - 1e-9; t += 1 / 30.0) trip.Tick(Feet(t, Gate.From + (Gate.To - Gate.From) * (float)((t - 1.5) / 0.5) * 0.9f, true));
        Assert.Empty(trip.Samples);
        trip.Tick(Feet(2, Gate.To, true));

        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(new MeasureSample(MoveMeasure.Gate, 1.5f), Assert.Single(trip.Samples));
    }

    [Fact]
    public void AGateThatNeverLetTheCharacterThroughIsNoSample()
    {
        var trip = AtGate();
        trip.Tick(Feet(0, Gate.From, false));
        trip.Tick(Feet(1.5, Gate.From, true));
        trip.Tick(Feet(2, Gate.From, false));
        trip.Tick(Feet(10, Gate.From, false));
        Assert.Empty(trip.Samples);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void AClosedOrMissingGateTimesOutAndReplans(bool? open)
    {
        var trip = AtGate();
        trip.Tick(Feet(0, Gate.From, open));
        var stopped = trip.Tick(Feet(10, Gate.From, open));
        Assert.False(stopped.Move);
        Assert.Equal(Gate.Id, stopped.Rejected?.Id);
        Assert.True(trip.Tick(Feet(10.1, Gate.From, open)).Replan);
    }
}
