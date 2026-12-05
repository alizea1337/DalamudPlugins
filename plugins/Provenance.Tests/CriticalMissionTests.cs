using Provenance.Modules.Cosmic.Logic;
using System;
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
    [InlineData(2, 0, 1199, true)]
    [InlineData(2, 0, 1200, false)]
    public void TheCurrentMissionEndsBeforeAnEligibleAlertCanBegin(int state, uint underway, long now, bool expected)
    {
        var demand = new CriticalDemand(state, 1200, 1024, 0, 80, 0, 80);
        Assert.Equal(expected, demand.CanStart(underway, 18, now));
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

    [Theory]
    [InlineData(true, false, true, nameof(CosmicBoundary.PlayerOperation), 0)]
    [InlineData(false, true, true, nameof(CosmicBoundary.GoalReached), 0)]
    [InlineData(false, false, true, nameof(CosmicBoundary.Critical), 1)]
    [InlineData(false, false, false, nameof(CosmicBoundary.Errands), 1)]
    public void TheCurrentPlanetsAlertIsTriedBeforeAnyTravelOrPurchases(bool playerIsInMech, bool finishedGoal,
        bool eligibleAlert, string expected, int expectedAttempts)
    {
        var attempts = 0;
        var next = CriticalSchedule.BetweenMissions(playerIsInMech, finishedGoal, () => { attempts++; return eligibleAlert; });
        Assert.Equal(expected, next.ToString());
        Assert.Equal(expectedAttempts, attempts);
    }

    [Fact]
    public void RemoteCollectionsUseTheRecordedAltitudeOnlyForTheGamesMatchingMarker()
    {
        Assert.Equal(51f, CriticalSites.Ground(38, -74, 776));
        Assert.Equal(-228.46f, CriticalSites.Ground(91, 396, 213));
        Assert.Equal(-56.61f, CriticalSites.Ground(101, 73, -476));
        Assert.Equal(167.62f, CriticalSites.Ground(192, -354, 226));
        Assert.Null(CriticalSites.Ground(91, -74, 776));
        Assert.Null(CriticalSites.Ground(0, -74, 776));
    }

    [Fact]
    public void OnlyTheLocallyRequestedInstanceCanBeReleasedAfterItsWorkersStop()
    {
        var utc = DateTimeOffset.FromUnixTimeSeconds(100);
        var owned = new CriticalIdentity(512, 1237, 8, 77, 1301);
        Assert.True(owned.FromRequest(77, 99, 101, 1200));
        Assert.False(owned.FromRequest(88, 99, 101, 1200));
        Assert.False(owned.FromRequest(77, 700, 701, 1200));
        var recovery = new CriticalRecovery(512, owned, utc.AddMinutes(20));
        Assert.Equal(CriticalRecoveryAction.Wait, recovery.Next(utc, true, 512, owned with { Ends = 1308 }, true));
        Assert.Equal(CriticalRecoveryAction.Wait, recovery.Next(utc, true, 512, owned with { Character = 78 }, true));
        Assert.Equal(CriticalRecoveryAction.Wait, recovery.Next(utc, true, 512, owned with { Territory = 1291 }, true));
        Assert.Equal(CriticalRecoveryAction.Wait, recovery.Next(utc, true, 512, owned with { Job = 9 }, true));
        Assert.Equal(CriticalRecoveryAction.Wait, recovery.Next(utc, true, 512, owned, false));
        Assert.Equal(CriticalRecoveryAction.Release, recovery.Next(utc, true, 512, owned, true));
        recovery.Sent(utc);
        Assert.Equal(CriticalRecoveryAction.Wait, recovery.Next(utc.AddSeconds(1), true, 512, owned, true));
        Assert.Equal(CriticalRecoveryAction.Release, recovery.Next(utc.AddSeconds(5), true, 512, owned, true));
        recovery.Sent(utc.AddSeconds(5));
        Assert.Equal(CriticalRecoveryAction.Wait, recovery.Next(utc.AddSeconds(12), true, 512, owned, true));
        Assert.Equal(CriticalRecoveryAction.Continue, recovery.Next(utc.AddSeconds(13), true, 0, null, false));
    }

    [Fact]
    public void RecoveredOrReplacedMissionsAreNeverAbandonedAndPassiveWaitingHasAnEnd()
    {
        var utc = DateTimeOffset.FromUnixTimeSeconds(100);
        var identity = new CriticalIdentity(512, 1237, 8, 77, 1300);
        var recovery = new CriticalRecovery(512, null, utc.AddSeconds(30));
        Assert.Equal(CriticalRecoveryAction.Wait, recovery.Next(utc, true, 512, identity, true));
        Assert.Equal(CriticalRecoveryAction.Wait, recovery.Next(utc, false, 0, null, false));
        Assert.Equal(CriticalRecoveryAction.Continue, recovery.Next(utc, true, 534, identity, true));
        Assert.Equal(CriticalRecoveryAction.NeedsPlayer, recovery.Next(utc.AddSeconds(30), true, 512, identity, true));
        Assert.Equal(CriticalRecoveryAction.Continue, recovery.Next(utc.AddSeconds(30), true, 0, null, false));
    }

    [Fact]
    public void ANewMultistepCraftIsDeferredBeforeAcceptance()
    {
        Assert.True(CriticalRecipe.Supported(1, 46849, [46849], 900));
        Assert.False(CriticalRecipe.Supported(2, 46849, [46849], 900));
        Assert.False(CriticalRecipe.Supported(1, 46851, [46849], 900));
    }

    [Fact]
    public void WhenTheGameClearsACriticalMissionOnlyItsPendingDeliveryNeedsAReceipt()
    {
        Assert.Equal(CriticalProgress.Wait, CriticalRecovery.Progress(false, 512, 0, false));
        Assert.Equal(CriticalProgress.Work, CriticalRecovery.Progress(true, 512, 512, true));
        Assert.Equal(CriticalProgress.Ended, CriticalRecovery.Progress(true, 512, 0, false));
        Assert.Equal(CriticalProgress.CheckDelivery, CriticalRecovery.Progress(true, 512, 0, true));
        Assert.Equal(CriticalProgress.Foreign, CriticalRecovery.Progress(true, 512, 518, false));
    }

    [Fact]
    public void Recovery_can_receive_the_original_ticket_after_its_first_frame()
    {
        var now = DateTimeOffset.UnixEpoch;
        var ticket = new CriticalIdentity(512, 1237, 16, 77, 1300);
        var recovery = new CriticalRecovery(512, null, now.AddMinutes(2));
        Assert.Equal(CriticalRecoveryAction.Wait, recovery.Next(now, true, 512, null, true));
        Assert.True(ticket.FromRequest(77, 99, 101, 1200));
        recovery.Claim(ticket);
        Assert.Equal(CriticalRecoveryAction.Release, recovery.Next(now.AddSeconds(30), true, 512, ticket, true));
        var replacement = ticket with { Ends = 1500 };
        recovery.Claim(replacement);
        Assert.Equal(CriticalRecoveryAction.Wait, recovery.Next(now.AddSeconds(31), true, 512, replacement, true));
    }
}
