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

    [Fact]
    public void AnInZoneTeleportMaySpendNoMoreThanTheBagsHoldEvenWithNoLimitSet()
    {
        // No limit set: what the bags hold (a teleport the game would refuse for want of gil isn't chosen).
        Assert.Equal(80, RunGil.Spendable(null, 80));
        // A limit with more left than the bags hold: the bags; with less: the limit.
        Assert.Equal(80, RunGil.Spendable(3000, 80));
        Assert.Equal(200, RunGil.Spendable(200, 5000));
        Assert.Equal(0, RunGil.Spendable(null, -5));
    }

    [Theory]
    // No run, or no limit set: never over it.
    [InlineData(null, 999, false)]
    [InlineData(500L, 499, false)]
    [InlineData(500L, 500, false)]
    [InlineData(500L, 501, true)]
    // Nothing left: only what costs nothing.
    [InlineData(0L, 0, false)]
    [InlineData(0L, 1, true)]
    public void ATeleportIsOverTheLimitWhenItCostsMoreThanIsLeft(long? left, long price, bool over)
        => Assert.Equal(over, RunGil.OverLimit(left, price));

    [Theory]
    [InlineData(true, false, TeleportRefusal.Walk)]
    [InlineData(true, true, TeleportRefusal.Walk)]
    [InlineData(false, false, TeleportRefusal.TryAgain)]
    [InlineData(false, true, TeleportRefusal.Fail)]
    public void ARefusedTeleportTheChoiceWantedInTheZoneWalksOnAtOnce(bool inZoneChoice, bool pastDeadline, TeleportRefusal next)
        // The choice's teleport within the zone is only a saving: refused (no gil, the game won't), or its cast cut short, the trip walks on
        // at once instead of standing for the step's 20 seconds. Any other teleport is tried again until its deadline, then fails.
        => Assert.Equal(next, TeleportRefusals.After(inZoneChoice, pastDeadline));
}
