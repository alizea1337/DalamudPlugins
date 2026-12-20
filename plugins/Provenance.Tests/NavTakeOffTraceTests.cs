using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class NavTakeOffTraceTests
{
    [Fact]
    public void AShortManualLaunchKeepsBothJumpOrdersAndTheFirstPushBetweenRegularSamples()
    {
        var trace = new TakeOffTrace();
        var start = new TripSense(1, Vector3.Zero, 2.29f, Mounted: true, Flying: false, Diving: false, Busy: false);
        var manual = start with { ManualTakeOff = true };
        var jump = DriverOrder.Off with { Press = TripPress.Jump };
        var air = start with { Flying = true, Position = new(0, 1.5f, 0) };

        trace.Sample(TripPhase.TakeOff, start, default);
        trace.Sample(TripPhase.TakeOff, manual with { Time = 1.01 }, default);
        trace.Sample(TripPhase.TakeOff, manual with { Time = 1.02 }, jump);
        trace.Sample(TripPhase.TakeOff, manual with { Time = 1.10, MoveState = 3 }, jump);
        trace.Sample(TripPhase.Cruise, air with { Time = 1.26 }, default);
        trace.Sample(TripPhase.Cruise, air with { Time = 1.28 }, DriverOrder.Off with { Move = true, Lift = true });
        trace.Sample(TripPhase.Cruise, air with { Time = 1.30 }, DriverOrder.Off with { Move = true, Heading = 2.41f });
        trace.Sample(TripPhase.Cruise, air with { Time = 1.52 }, default);

        var early = Assert.IsType<string>(trace.Pending);
        Assert.Contains("0.01 TakeOff", early);
        Assert.Contains("m0 manual -> hold h0.00 p0.00 Jump", early);
        Assert.Contains("m3 manual -> hold h0.00 p0.00 Jump", early);
        Assert.Contains("0.26 Cruise", early);
        Assert.Contains("fly -> lift", early);
        Assert.Contains("fly -> go h2.41", early);
        Assert.Contains("0.52 Cruise", early);
        var finished = Assert.IsType<string>(trace.Sample(null, air with { Time = 1.60 }, default));
        Assert.Equal(early.Replace(" (pending)", ""), finished);
    }

    [Fact]
    public void A_release_between_two_attempts_keeps_the_retry_even_between_samples()
    {
        var trace = new TakeOffTrace();
        var ground = new TripSense(1, Vector3.Zero, 0, Mounted: true, Flying: false, Diving: false, Busy: false);
        var jump = DriverOrder.Off with { Press = TripPress.Jump };
        trace.Sample(TripPhase.TakeOff, ground, default);
        trace.Sample(TripPhase.TakeOff, ground with { Time = 1.01 }, jump);
        trace.Sample(TripPhase.TakeOff, ground with { Time = 1.02 }, jump);
        trace.Sample(TripPhase.TakeOff, ground with { Time = 1.03 }, default);
        trace.Sample(TripPhase.TakeOff, ground with { Time = 1.04 }, jump);
        trace.Sample(TripPhase.TakeOff, ground with { Time = 1.05, MoveState = 3 }, jump);
        trace.Sample(TripPhase.TakeOff, ground with { Time = 1.06 }, default);
        trace.Sample(TripPhase.TakeOff, ground with { Time = 1.07, MoveState = 3 }, jump);
        var line = Assert.IsType<string>(trace.Pending);
        Assert.Contains("0.04 TakeOff", line);
        Assert.Contains("0.07 TakeOff", line);
        Assert.DoesNotContain("0.02 TakeOff", line);
    }

    [Fact]
    public void Rapid_retries_cannot_crowd_out_the_first_forward_push_or_final_regular_sample()
    {
        var trace = new TakeOffTrace();
        var ground = new TripSense(1, Vector3.Zero, 0, Mounted: true, Flying: false, Diving: false, Busy: false);
        for (var i = 0; i < 144 * 6; i++)
            trace.Sample(TripPhase.TakeOff, ground with { Time = 1 + i / 144.0 },
                DriverOrder.Off with { Press = i % 2 == 0 ? TripPress.Jump : TripPress.None });
        trace.Sample(TripPhase.Cruise, ground with { Time = 6.99, Flying = true }, DriverOrder.Off with { Move = true });
        trace.Sample(TripPhase.Cruise, ground with { Time = 7, Flying = true }, default);
        var line = Assert.IsType<string>(trace.Pending);
        Assert.InRange(line.Split(" | ").Length - 1, 27, 45);
        Assert.Contains("fly -> go", line);
        Assert.Contains("6.00 Cruise", line);
    }

    [Fact]
    public void HeldInputsAndRetriesAddOnlyOneSamplePerLaunchEventAndResetOnTheNextFlight()
    {
        var trace = new TakeOffTrace();
        foreach (var start in new[] { 1, 10 })
        {
            var ground = new TripSense(start, Vector3.Zero, 0, Mounted: true, Flying: false, Diving: false, Busy: false);
            trace.Sample(TripPhase.TakeOff, ground, default);
            for (var frame = 1; frame <= 6 * 144; frame++)
            {
                var flying = frame > 72;
                var sense = ground with { Time = start + frame / 144.0, ManualTakeOff = flying ? null : false, Flying = flying };
                var order = DriverOrder.Off with
                {
                    Move = true, Creep = frame % 2 == 1, Press = flying ? TripPress.None : TripPress.Jump,
                };
                trace.Sample(flying ? TripPhase.Cruise : TripPhase.TakeOff, sense, order);
            }

            var line = Assert.IsType<string>(trace.Sample(TripPhase.Cruise, ground with { Time = start + 6.1 }, default));
            // 25 timed samples including both endpoints, plus creep and full movement once each on the ground and in flight.
            Assert.Equal(25 + 4, line.Split(" | ").Length - 1);
            Assert.Contains("0.01 TakeOff", line);
            Assert.Contains("auto -> creep", line);
            Assert.Contains("auto -> go", line);
            Assert.Contains("fly -> creep", line);
            Assert.Contains("fly -> go", line);
            Assert.Contains("6.00 Cruise", line);
            Assert.Null(trace.Pending);
        }
    }

    [Fact]
    public void AReportCopiedBeforeTheSixSecondTraceFinishesIncludesTheSamplesWithoutConsumingThem()
    {
        var trace = new TakeOffTrace();
        var sense = new TripSense(1, new Vector3(12, 14, 16), 0, Mounted: true, Flying: false, Diving: false, Busy: false, ManualTakeOff: true);
        var jump = default(DriverOrder) with { Press = TripPress.Jump };
        Assert.Null(trace.Pending);
        Assert.Null(trace.Sample(TripPhase.TakeOff, sense, jump));
        var early = Assert.IsType<string>(trace.Pending);
        Assert.Contains("(pending)", early);
        Assert.Contains("manual -> hold", early);
        Assert.Contains("Jump", early);
        Assert.Contains("(12.0 14.0 16.0)", early);
        Assert.Null(trace.Sample(TripPhase.Cruise, sense with { Time = 1.3, Flying = true, Position = new(12, 18, 16) },
            default(DriverOrder) with { Move = true, Lift = true }));
        Assert.Contains("-> lift", Assert.IsType<string>(trace.Pending));

        var finished = Assert.IsType<string>(trace.Sample(TripPhase.Cruise, sense with { Time = 7.1, Flying = true }, default));
        Assert.DoesNotContain("pending", finished);
        Assert.Contains("manual -> hold", finished);
        Assert.Contains("-> lift", finished);
        Assert.Null(trace.Pending);
        Assert.Null(trace.Sample(TripPhase.Cruise, sense with { Time = 7.2, Flying = true }, default));
    }
}
