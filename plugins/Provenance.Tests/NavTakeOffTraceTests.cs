using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class NavTakeOffTraceTests
{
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
