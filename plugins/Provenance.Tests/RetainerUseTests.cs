using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public sealed class RetainerUseTests
{
    [Fact]
    public void ARetainerWithoutASubscriptionDoesNotCountUntilItIsBack()
    {
        var gone = RetainerUse.Opened.Read(available: false);
        Assert.False(gone.Usable);
        Assert.False(gone.Read(available: false).Usable);
        Assert.True(gone.Read(available: true).Usable);
    }

    [Fact]
    public void OneThatWouldNotOpenStaysOutThoughTheListCallsItAvailable()
    {
        var stuck = RetainerUse.Opened.DidNotOpen();
        Assert.False(stuck.Usable);
        Assert.False(stuck.Read(available: true).Usable);
        // Its list entry going away and coming back is a renewed subscription.
        Assert.True(stuck.Read(available: false).Read(available: true).Usable);
    }
}
