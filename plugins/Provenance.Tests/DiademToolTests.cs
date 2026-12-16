using System;
using Provenance.Modules.Diadem.Logic;
using Xunit;
using static Provenance.Modules.Diadem.Logic.DiademToolBlock;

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
        Assert.True(tool.Ready(now, wearing: true, block: None, Equip));
        Assert.False(tool.Ready(now, false, Occupied, Equip));
        Assert.Equal(0, presses);
        Assert.False(tool.Ready(now, false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(1), false, None, Equip));
        Assert.Equal(1, presses);
        Assert.True(tool.Ready(now.AddSeconds(2), true, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(3), false, None, Equip));
        Assert.Equal(2, presses);
        Assert.False(tool.Ready(now.AddSeconds(14), false, None, Equip));
        Assert.NotNull(tool.Failure);
        Assert.Equal(2, presses);
    }

    [Fact]
    public void ThirtySecondsWithoutAToolCheckDoNotSpendTheEquipDeadline()
    {
        var tool = new DiademTool(30302);
        var now = DateTime.UnixEpoch;
        var presses = 0;
        bool Equip(uint _) { ++presses; return true; }

        Assert.False(tool.Ready(now, false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(30), false, None, Equip));
        Assert.Null(tool.Failure);
        Assert.Equal(1, presses);
        Assert.False(tool.Ready(now.AddSeconds(39), false, None, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(40), false, None, Equip));
        Assert.NotNull(tool.Failure);
    }

    [Fact]
    public void PausingWhileTheGathererCannotChangeToolsPreservesOnlyTheActiveTime()
    {
        var tool = new DiademTool(30302);
        var now = DateTime.UnixEpoch;
        bool Equip(uint _) => true;
        Assert.False(tool.Ready(now, false, None, Equip));
        tool.Pause(now.AddSeconds(4));
        tool.Pause(now.AddSeconds(20));
        Assert.False(tool.Ready(now.AddSeconds(21), false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(26), false, None, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(27), false, None, Equip));
        Assert.NotNull(tool.Failure);
    }

    [Fact]
    public void BlockedTimeNeitherStartsNorSpendsTheTenSecondsAvailableToEquip()
    {
        var tool = new DiademTool(30302);
        var now = DateTime.UnixEpoch;
        var presses = 0;
        bool Equip(uint _) { ++presses; return true; }

        Assert.False(tool.Ready(now, false, Occupied, Equip));
        Assert.False(tool.Ready(now.AddSeconds(30), false, None, Equip));
        Assert.Null(tool.Failure);
        Assert.Equal(1, presses);
        Assert.False(tool.Ready(now.AddSeconds(34), false, Occupied, Equip));
        Assert.False(tool.Ready(now.AddSeconds(60), false, Occupied, Equip));
        Assert.Null(tool.Failure);
        Assert.Equal(1, presses);
        Assert.False(tool.Ready(now.AddSeconds(90), false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(95), false, None, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(96), false, None, Equip));
        Assert.NotNull(tool.Failure);
    }

    [Fact]
    public void TwoMinutesOfContinuousBlockingStopsWithTheSameReasonShownWhileWaiting()
    {
        var now = DateTime.UnixEpoch;
        bool Equip(uint _) => throw new InvalidOperationException();

        foreach (var (block, reason) in new[] { (GearsetWindow, "gearset window"), (Occupied, "busy"),
            (Mounted, "mounted"), (Scene, "scene") })
        {
            var tool = new DiademTool(30302);
            Assert.False(tool.Ready(now, false, block, Equip));
            Assert.Contains(reason, tool.Status);
            Assert.False(tool.Ready(now.AddSeconds(119), false, block, Equip));
            Assert.Null(tool.Failure);
            Assert.False(tool.Ready(now.AddMinutes(2), false, block, Equip));
            Assert.Contains(reason, tool.Failure);
        }
    }

    [Fact]
    public void AnUnobservedIntervalEndingInASceneCannotSpendTheEntireEquipDeadline()
    {
        var tool = new DiademTool(30302);
        var now = DateTime.UnixEpoch;
        bool Equip(uint _) => true;
        Assert.False(tool.Ready(now, false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(12), false, Scene, Equip));
        Assert.False(tool.Ready(now.AddSeconds(13), false, None, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(23), false, None, Equip));
        Assert.NotNull(tool.Failure);
    }

    [Fact]
    public void PausedFramesStillBoundAnExistingSceneBlockWhenGearIsUnreadable()
    {
        var tool = new DiademTool(30302);
        var now = DateTime.UnixEpoch;
        Assert.False(tool.Ready(now, false, Scene, _ => throw new InvalidOperationException()));
        tool.Pause(now.AddSeconds(119));
        Assert.Null(tool.Failure);
        tool.Pause(now.AddMinutes(2));
        Assert.Contains("scene", tool.Failure);
    }

    [Fact]
    public void OnlyAnUnblockedFrameRestartsTheTwoMinuteWait()
    {
        var tool = new DiademTool(30302);
        var now = DateTime.UnixEpoch;
        bool Equip(uint _) => true;
        Assert.False(tool.Ready(now, false, GearsetWindow, Equip));
        Assert.False(tool.Ready(now.AddSeconds(119), false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(120), false, Occupied, Equip));
        Assert.False(tool.Ready(now.AddSeconds(239), false, Mounted, Equip));
        Assert.Contains("mounted", tool.Status);
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(240), false, Scene, Equip));
        Assert.Contains("scene", tool.Failure);
    }

    [Fact]
    public void ATemporaryRefusalAndAnUnconfirmedEquipCanBothRecover()
    {
        var tool = new DiademTool(30302);
        var now = DateTime.UnixEpoch;
        var presses = 0;
        bool Equip(uint _) => ++presses > 1;
        Assert.False(tool.Ready(now, false, None, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(1), false, None, Equip));
        Assert.Equal(1, presses);
        Assert.False(tool.Ready(now.AddSeconds(3), false, None, Equip));
        Assert.Equal(2, presses);
        Assert.False(tool.Ready(now.AddSeconds(6), false, None, Equip));
        Assert.Equal(3, presses);
        Assert.True(tool.Ready(now.AddSeconds(9), true, Occupied, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(10), false, None, Equip));
        Assert.Equal(4, presses);
    }

    [Fact]
    public void ChangingClassDuringGatheringRefusesWithoutSwitchingGearsetOrEquipping()
    {
        var tool = new DiademTool(30302);
        var now = DateTime.UnixEpoch;
        var presses = 0;
        bool Equip(uint _) { ++presses; return true; }
        Assert.True(tool.Ready(now, true, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(1), false, ClassChanged, Equip));
        Assert.Equal(0, presses);
        Assert.Contains("class", tool.Failure);
    }

    [Fact]
    public void AnUnavailableToolRefusesWithAReason()
    {
        var tool = new DiademTool(30302);
        var presses = 0;
        bool Equip(uint _) { ++presses; return false; }
        for (var second = 0; second < 10; ++second)
        {
            Assert.False(tool.Ready(DateTime.UnixEpoch.AddSeconds(second), false, None, Equip));
            Assert.Null(tool.Failure);
        }
        Assert.False(tool.Ready(DateTime.UnixEpoch.AddSeconds(10), false, None, Equip));
        Assert.NotNull(tool.Failure);
        Assert.Contains("Armoury Chest", tool.Failure);
        Assert.Equal(3, presses);
    }
}
