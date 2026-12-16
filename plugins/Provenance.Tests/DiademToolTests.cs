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
    public void AnUnavailableToolRefusesWithAReason()
    {
        var tool = new DiademTool(30302);
        Assert.False(tool.Ready(DateTime.UnixEpoch, false, true, _ => false));
        Assert.NotNull(tool.Failure);
    }
}
