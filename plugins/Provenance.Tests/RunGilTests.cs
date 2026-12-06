using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// What a run may still spend under the Security tab's gil limit, for the travel code (a teleport within the zone is held to it): the
/// limit less what the bags lost since the run started; no limit outside a run or with the limit off.
/// </summary>
public class RunGilTests
{
    [Fact]
    public void TheGilLeftIsTheLimitLessWhatTheRunHasSpentSinceItStarted()
    {
        var gil = new RunGil();
        // No run: no limit.
        Assert.Null(gil.Left(5000, 100_000));
        long bags = 100_000;
        var reads = 0;
        gil.Watch(running: true, () => { reads++; return bags; });
        Assert.Equal(5000, gil.Left(5000, bags));
        // Spent 1,200 on teleports and a vendor; the bags are read only when the run starts.
        bags = 98_800;
        gil.Watch(running: true, () => { reads++; return bags; });
        Assert.Equal(1, reads);
        Assert.Equal(3800, gil.Left(5000, bags));
        // Over the limit: nothing left (never below 0). The limit off: no limit.
        Assert.Equal(0, gil.Left(5000, 90_000));
        Assert.Null(gil.Left(0, bags));
        // The run ends; the next one starts from its own bags.
        gil.Watch(running: false, () => bags);
        Assert.Null(gil.Left(5000, bags));
        gil.Watch(running: true, () => bags);
        Assert.Equal(5000, gil.Left(5000, bags));
    }
}
