using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class AreaLoadTests
{
    [Fact]
    public void SameZoneTeleportIsRecognisedOnTheNextSafeWorkerTick()
    {
        var loads = new AreaLoads();
        var teleport = loads.Sequence;
        // The destination is already the current territory. Only a later loading screen confirms the hop.
        Assert.False(loads.FinishedSince(teleport));
        loads.Observe(true);  // Only the framework observer runs during the screen.
        Assert.False(loads.FinishedSince(teleport));
        loads.Observe(false);
        Assert.True(loads.FinishedSince(teleport));
    }

    [Fact]
    public void ANewDoorOrConnectingTripCannotUseAnEarlierLoad()
    {
        var loads = new AreaLoads();
        var firstLeg = loads.Sequence;
        loads.Observe(true);
        loads.Observe(false);
        var door = loads.Sequence;
        Assert.True(loads.FinishedSince(firstLeg));
        Assert.False(loads.FinishedSince(door));
        loads.Observe(false);
        Assert.False(loads.FinishedSince(door));
        loads.Observe(true);
        var firstLoadingFrame = loads.Sequence;
        loads.Observe(true);
        loads.Observe(false);
        Assert.True(loads.FinishedSince(door));
        Assert.False(loads.FinishedSince(firstLoadingFrame));
    }
}
