using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public class CriticalMissionTests
{
    [Fact]
    public void TheFirstGaugeUsesTheHighHalfAndCompletedSitesStopRequestingThatJob()
    {
        var demand = new CriticalDemand(2, 2200, (1u << 16 | 1u << 24) | 1024, 20, 100, 50, 50);
        Assert.True(demand.Wants(8));
        Assert.True(demand.Wants(16));
        Assert.False(demand.Wants(18));
        Assert.False(demand.Wants(7));
        Assert.False(demand.Wants(19));
    }

    [Theory]
    [InlineData(2, 0, 1000, true)]
    [InlineData(2, 48, 1000, false)]
    [InlineData(1, 0, 1000, false)]
    [InlineData(5, 0, 1000, false)]
    [InlineData(2, 0, 1190, false)]
    public void TheCurrentMissionEndsBeforeAnEligibleAlertCanBegin(int state, uint underway, long now, bool expected)
    {
        var demand = new CriticalDemand(state, 1200, 1024, 0, 80, 0, 80);
        Assert.Equal(expected, demand.CanStart(underway, 18, now, 90));
    }

    [Fact]
    public void DeliveryMustClearTheMissionAndConfirmTheCharactersOwnRewardOrCollectionDialogue()
    {
        var before = new CriticalReward(50, 100, -1, false);
        Assert.False(before.Confirmed(42, true, new(80, 110, 0, true)));
        Assert.False(before.Confirmed(0, false, new(50, 100, 0, false)));
        Assert.True(before.Confirmed(0, true, before));
        Assert.True(before.Confirmed(0, false, new(60, 100, -1, false)));
        Assert.True(before.Confirmed(0, false, new(50, 110, -1, false)));
        Assert.True(before.Confirmed(0, false, new(50, 100, -1, true)));
        Assert.True(new CriticalReward(50, 100, 15, true).Confirmed(0, false, new(50, 100, 16, true)));
        Assert.False(new CriticalReward(50, 100, 15, true).Confirmed(0, false, new(50, 100, 14, true)));
    }
}
