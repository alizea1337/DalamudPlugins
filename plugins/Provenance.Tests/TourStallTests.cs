using System.Numerics;
using Provenance.Modules.Sightseeing.Logic;
using Xunit;

namespace Provenance.Tests;

public class TourStallTests
{
    [Fact]
    public void TwoVistasInARowThatFailWithoutTheCharacterMovingEndTheTour()
    {
        // Camp Riversmeet: the take-off was blocked, and every later vista failed in a moment from the same spot.
        var stall = new TourStall();
        var here = new Vector3(-90, 222, 34);
        Assert.False(stall.Ended(here, 397, here, 397, problem: true));
        Assert.True(stall.Ended(here, 397, here + new Vector3(1, 0, 0), 397, problem: true));
    }

    [Fact]
    public void MovingOrRecordingInBetweenStartsTheCountAgain()
    {
        var stall = new TourStall();
        var here = new Vector3(0, 0, 0);
        Assert.False(stall.Ended(here, 397, here, 397, problem: true));
        Assert.False(stall.Ended(here, 397, here + new Vector3(0, 0, 40), 397, problem: true));
        Assert.False(stall.Ended(here, 397, here, 397, problem: true));
        Assert.False(stall.Ended(here, 397, here, 397, problem: false));
        Assert.False(stall.Ended(here, 397, here, 397, problem: true));
        Assert.False(stall.Ended(here, 397, here, 140, problem: true));
    }
}
