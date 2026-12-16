using System;
using Provenance.Modules.Diadem.Logic;
using Xunit;
using static Provenance.Modules.Diadem.Logic.DiademToolBlock;

namespace Provenance.Tests;

public class DiademToolTests
{
    private static DiademTool MinerTool(uint startingJob = 16) => new(30302, startingJob, targetJob: 16);

    [Fact]
    public void AChangedMainHandPausesGatheringUntilTheRequestedToolIsWornAgain()
    {
        var tool = MinerTool();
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
        Assert.Null(tool.Failure);
        Assert.Equal(2, presses);
        AssertTimeoutAfter(tool, now.AddSeconds(14), 9, Equip);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(29)]
    [InlineData(30)]
    public void AGapEndingUnblockedSpendsOneSecondOfTheEquipDeadline(int seconds)
    {
        var tool = MinerTool();
        var now = DateTime.UnixEpoch;
        var presses = 0;
        bool Equip(uint _) { ++presses; return true; }

        Assert.False(tool.Ready(now, false, None, Equip));
        now = now.AddSeconds(seconds);
        Assert.False(tool.Ready(now, false, None, Equip));
        Assert.Null(tool.Failure);
        Assert.Equal(1, presses);
        AssertTimeoutAfter(tool, now, 9, Equip);
    }

    [Fact]
    public void PausingWhileTheGathererCannotChangeToolsPreservesOnlyTheActiveTime()
    {
        var tool = MinerTool();
        var now = DateTime.UnixEpoch;
        bool Equip(uint _) => true;
        Assert.False(tool.Ready(now, false, None, Equip));
        tool.Pause(now.AddSeconds(4));
        tool.Pause(now.AddSeconds(20));
        Assert.False(tool.Ready(now.AddSeconds(21), false, None, Equip));
        Assert.Null(tool.Failure);
        AssertTimeoutAfter(tool, now.AddSeconds(21), 9, Equip);
    }

    [Fact]
    public void BlockedTimeNeitherStartsNorSpendsTheTenSecondsAvailableToEquip()
    {
        var tool = MinerTool();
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
        Assert.Null(tool.Failure);
        AssertTimeoutAfter(tool, now.AddSeconds(90), 9, Equip);
    }

    [Fact]
    public void TwoMinutesOfContinuousBlockingStopsWithTheSameReasonShownWhileWaiting()
    {
        var now = DateTime.UnixEpoch;
        bool Equip(uint _) => throw new InvalidOperationException();

        foreach (var (block, reason) in new[] { (GearsetWindow, "gearset window"), (Occupied, "busy"),
            (Mounted, "mounted"), (Scene, "scene") })
        {
            var tool = MinerTool();
            Assert.False(tool.Ready(now, false, block, Equip));
            Assert.Contains(reason, tool.Status);
            Assert.False(tool.Ready(now.AddSeconds(119), false, block, Equip));
            Assert.Null(tool.Failure);
            Assert.False(tool.Ready(now.AddMinutes(2), false, block, Equip));
            Assert.Contains(reason, tool.Failure);
        }
    }

    [Theory]
    [InlineData(9)]
    [InlineData(12)]
    public void AGapEndingInASceneSpendsOneSecondOfTheEquipDeadline(int seconds)
    {
        var tool = MinerTool();
        var now = DateTime.UnixEpoch;
        bool Equip(uint _) => true;
        Assert.False(tool.Ready(now, false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(seconds), false, Scene, Equip));
        Assert.False(tool.Ready(now.AddSeconds(13), false, None, Equip));
        Assert.Null(tool.Failure);
        AssertTimeoutAfter(tool, now.AddSeconds(13), 9, Equip);
    }

    [Fact]
    public void ASeparatePauseClearsTheBlockAndTheNextBlockGetsTwoMinutes()
    {
        var tool = MinerTool();
        var now = DateTime.UnixEpoch;
        bool Equip(uint _) => throw new InvalidOperationException();
        Assert.False(tool.Ready(now, false, Scene, Equip));
        tool.Pause(now.AddSeconds(119));
        Assert.Null(tool.Failure);
        tool.Pause(now.AddMinutes(2));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(121), false, Mounted, Equip));
        Assert.False(tool.Ready(now.AddSeconds(240), false, Mounted, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(241), false, Mounted, Equip));
        Assert.Contains("mounted", tool.Failure);
        Assert.DoesNotContain("scene", tool.Failure);
    }

    [Fact]
    public void OneOrTwoClearFramesCannotExtendTheWaitAndTheCurrentBlockIsReported()
    {
        var tool = MinerTool();
        var now = DateTime.UnixEpoch;
        bool Equip(uint _) => true;
        Assert.False(tool.Ready(now, false, GearsetWindow, Equip));
        Assert.False(tool.Ready(now.AddSeconds(60), false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(61), false, Occupied, Equip));
        Assert.False(tool.Ready(now.AddSeconds(118), false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(119), false, None, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(120), false, Mounted, Equip));
        Assert.Contains("mounted", tool.Status);
        Assert.Contains("mounted", tool.Failure);
        Assert.DoesNotContain("gearset window", tool.Failure);
    }

    [Fact]
    public void ThreeConsecutiveUnblockedFramesRestartTheTwoMinuteWait()
    {
        var tool = MinerTool();
        var now = DateTime.UnixEpoch;
        bool Equip(uint _) => true;
        Assert.False(tool.Ready(now, false, GearsetWindow, Equip));
        Assert.False(tool.Ready(now.AddSeconds(117), false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(118), false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(119), false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(120), false, Occupied, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(239), false, Mounted, Equip));
        Assert.Contains("mounted", tool.Status);
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(240), false, Scene, Equip));
        Assert.Contains("scene", tool.Failure);
    }

    [Fact]
    public void ATemporaryRefusalAndAnUnconfirmedEquipCanBothRecover()
    {
        var tool = MinerTool();
        var now = DateTime.UnixEpoch;
        var presses = 0;
        bool Equip(uint _) => ++presses > 1;
        Assert.False(tool.Ready(now, false, None, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(1), false, None, Equip));
        Assert.Equal(1, presses);
        Assert.False(tool.Ready(now.AddSeconds(2), false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(3), false, None, Equip));
        Assert.Equal(2, presses);
        Assert.False(tool.Ready(now.AddSeconds(4), false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(5), false, None, Equip));
        Assert.False(tool.Ready(now.AddSeconds(6), false, None, Equip));
        Assert.Equal(3, presses);
        Assert.True(tool.Ready(now.AddSeconds(9), true, Occupied, Equip));
        Assert.Null(tool.Failure);
        Assert.False(tool.Ready(now.AddSeconds(10), false, None, Equip));
        Assert.Equal(4, presses);
    }

    [Fact]
    public void TheStartingClassMaySwitchOnceAtEquipAndNeverAgainAfterReachingTheTarget()
    {
        var tool = MinerTool(startingJob: 17);
        var now = DateTime.UnixEpoch;
        var deadline = now.AddSeconds(25);
        var requests = 0;
        int Gearset(uint job) { Assert.Equal(16u, job); return 7; }
        bool Switch(int set) { Assert.Equal(7, set); ++requests; return true; }

        Assert.True(tool.CheckJob(17, now, equipBy: null));
        Assert.True(tool.CheckJob(17, now, deadline));
        foreach (var block in new[] { Scene, Mounted, GearsetWindow, Occupied })
            tool.RequestGearset(block, Gearset, Switch);
        Assert.Equal(0, requests);
        tool.RequestGearset(None, Gearset, Switch);
        Assert.Equal(1, requests);
        Assert.True(tool.CheckJob(17, now.AddSeconds(3), deadline));
        tool.RequestGearset(None, Gearset, Switch);
        Assert.Equal(1, requests);
        Assert.True(tool.CheckJob(16, now.AddSeconds(4), deadline));
        Assert.True(tool.Ready(now.AddSeconds(4), true, None, _ => throw new InvalidOperationException()));
        Assert.Null(tool.Failure);

        Assert.False(tool.CheckJob(17, now.AddSeconds(5), equipBy: null));
        Assert.Contains("You changed class during the Diadem trip", tool.Failure);
        tool.RequestGearset(None, Gearset, Switch);
        Assert.Equal(1, requests);
    }

    [Fact]
    public void TheStartingClassCannotChangeBeforeTheGearsetRequest()
    {
        var tool = MinerTool(startingJob: 17);
        Assert.False(tool.CheckJob(16, DateTime.UnixEpoch, equipBy: null));
        Assert.Contains("You changed class during the Diadem trip", tool.Failure);
    }

    [Fact]
    public void ARequestedGearsetAllowsOnlyTheTargetClass()
    {
        var tool = MinerTool(startingJob: 17);
        var now = DateTime.UnixEpoch;
        var deadline = now.AddSeconds(25);
        Assert.True(tool.CheckJob(17, now, deadline));
        tool.RequestGearset(None, _ => 7, _ => true);
        Assert.False(tool.CheckJob(18, now.AddSeconds(1), deadline));
        Assert.Contains("You changed class during the Diadem trip", tool.Failure);
    }

    [Fact]
    public void AnUnconfirmedStartingGearsetSwitchStopsAtTheEquipDeadline()
    {
        var tool = MinerTool(startingJob: 17);
        var now = DateTime.UnixEpoch;
        var deadline = now.AddSeconds(25);
        Assert.True(tool.CheckJob(17, now, deadline));
        tool.RequestGearset(None, _ => 7, _ => true);
        Assert.True(tool.CheckJob(17, deadline.AddSeconds(-1), deadline));
        Assert.False(tool.CheckJob(17, deadline, deadline));
        Assert.Contains("Could not change to the gathering job", tool.Failure);
    }

    [Fact]
    public void ARejectedGearsetCannotAuthoriseAManualSwitch()
    {
        var tool = MinerTool(startingJob: 17);
        var now = DateTime.UnixEpoch;
        var deadline = now.AddSeconds(25);
        Assert.True(tool.CheckJob(17, now, deadline));
        tool.RequestGearset(None, _ => 7, _ => false);
        Assert.Contains("Could not change to the gathering job", tool.Failure);
        Assert.False(tool.CheckJob(16, now.AddSeconds(1), deadline));
    }

    [Fact]
    public void AStartingGearsetThatDisappearsBeforeEquipStopsWithoutSwitching()
    {
        var tool = MinerTool(startingJob: 17);
        tool.RequestGearset(None, _ => -1, _ => throw new InvalidOperationException());
        Assert.Contains("Save a gearset", tool.Failure);
    }

    [Fact]
    public void ChangingClassDuringGatheringRefusesWithoutSwitchingGearsetOrEquipping()
    {
        var tool = MinerTool();
        var now = DateTime.UnixEpoch;
        var presses = 0;
        bool Equip(uint _) { ++presses; return true; }
        Assert.True(tool.Ready(now, true, None, Equip));
        Assert.False(tool.CheckJob(17, now.AddSeconds(1), equipBy: null));
        tool.RequestGearset(None, _ => 7, _ => throw new InvalidOperationException());
        Assert.Equal(0, presses);
        Assert.Contains("You changed class during the Diadem trip", tool.Failure);
    }

    [Fact]
    public void AnUnavailableToolRefusesWithAReason()
    {
        var tool = MinerTool();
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

    private static void AssertTimeoutAfter(DiademTool tool, DateTime now, int seconds, Func<uint, bool> equip)
    {
        for (var i = 1; i <= seconds; ++i)
        {
            Assert.Null(tool.Failure);
            Assert.False(tool.Ready(now.AddSeconds(i), false, None, equip));
        }
        Assert.NotNull(tool.Failure);
    }
}
