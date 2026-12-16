using System;
using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class DiademToolTests
{
    [Fact]
    public void AChangedMainHandPausesGatheringUntilTheRequestedToolIsWornAgain()
    {
        var tool = new DiademTool(30302);
        var now = DateTime.UnixEpoch;
        var presses = 0;
        bool Equip(uint id) { Assert.Equal(30302u, id); ++presses; return true; }
        Assert.True(tool.Ready(now, wearing: true, canEquip: true, Equip));
        Assert.False(tool.Ready(now, false, false, Equip));
        Assert.Equal(0, presses);
        Assert.False(tool.Ready(now, false, true, Equip));
        Assert.False(tool.Ready(now.AddSeconds(1), false, true, Equip));
        Assert.Equal(1, presses);
        Assert.True(tool.Ready(now.AddSeconds(2), true, true, Equip));
        Assert.False(tool.Ready(now.AddSeconds(3), false, true, Equip));
        Assert.Equal(2, presses);
        Assert.False(tool.Ready(now.AddSeconds(14), false, true, Equip));
        Assert.NotNull(tool.Failure);
        Assert.Equal(2, presses);
    }

    [Fact]
    public void BlockedTimeNeitherStartsNorSpendsTheTenSecondsAvailableToEquip()
    {
        var tool = new DiademTool(30302);
        var now = DateTime.UnixEpoch;
        var presses = 0;
        bool Equip(uint _) { ++presses; return true; }

        Assert.False(tool.Ready(now, false, false, Equip));
        Assert.False(tool.Ready(now.AddSeconds(30), false, true, Equip));
        Assert.Null(tool.Failure);
        Assert.Equal(1, presses);
        Assert.False(tool.Ready(now.AddSeconds(34), false, false, Equip));
        Assert.False(tool.Ready(now.AddSeconds(60), false, false, Equip));
        Assert.Null(tool.Failure);
        Assert.Equal(1, presses);
        Assert.False(tool.Ready(now.AddSeconds(90), false, true, Equip));
        Assert.False(tool.Ready(now.AddSeconds(95), false, true, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(96), false, true, Equip));
        Assert.NotNull(tool.Failure);
    }

    [Fact]
    public void ATemporaryRefusalAndAnUnconfirmedEquipCanBothRecover()
    {
        var tool = new DiademTool(30302);
        var now = DateTime.UnixEpoch;
        var presses = 0;
        bool Equip(uint _) => ++presses > 1;
        Assert.False(tool.Ready(now, false, true, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(1), false, true, Equip));
        Assert.Equal(1, presses);
        Assert.False(tool.Ready(now.AddSeconds(3), false, true, Equip));
        Assert.Equal(2, presses);
        Assert.False(tool.Ready(now.AddSeconds(6), false, true, Equip));
        Assert.Equal(3, presses);
        Assert.True(tool.Ready(now.AddSeconds(9), true, false, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(10), false, true, Equip));
        Assert.Equal(4, presses);
    }

    [Fact]
    public void ARetryOfTheGatheringGearsetDoesNotSpendTheToolAttempts()
    {
        var tool = new DiademTool(30302);
        var now = DateTime.UnixEpoch;
        var presses = 0;
        var switches = 0;
        void RestoreJob() => ++switches;
        bool Equip(uint _) { ++presses; return true; }
        Assert.False(tool.Ready(now.AddSeconds(-30), false, false, Equip, RestoreJob));
        Assert.Equal(0, switches);
        for (var second = 0; second < 7; ++second)
            Assert.False(tool.Ready(now.AddSeconds(second), false, true, Equip, RestoreJob));
        Assert.Equal(3, switches);
        Assert.Equal(0, presses);
        Assert.False(tool.Ready(now.AddSeconds(7), false, true, Equip));
        Assert.False(tool.Ready(now.AddSeconds(10), false, true, Equip));
        Assert.Equal(2, presses);
        Assert.Null(tool.Failure);
        Assert.True(tool.Ready(now.AddSeconds(11), true, true, Equip));

        Assert.False(tool.Ready(now.AddSeconds(12), false, true, Equip, RestoreJob));
        Assert.False(tool.Ready(now.AddSeconds(22), false, true, Equip, RestoreJob));
        Assert.Equal(4, switches);
        Assert.Contains("gathering job", tool.Failure);
        Assert.Equal(2, presses);
    }

    [Fact]
    public void AnUnavailableToolRefusesWithAReason()
    {
        var tool = new DiademTool(30302);
        var presses = 0;
        bool Equip(uint _) { ++presses; return false; }
        for (var second = 0; second < 10; ++second)
        {
            Assert.False(tool.Ready(DateTime.UnixEpoch.AddSeconds(second), false, true, Equip));
            Assert.Null(tool.Failure);
        }
        Assert.False(tool.Ready(DateTime.UnixEpoch.AddSeconds(10), false, true, Equip));
        Assert.NotNull(tool.Failure);
        Assert.Contains("Armoury Chest", tool.Failure);
        Assert.Equal(3, presses);
    }
}
