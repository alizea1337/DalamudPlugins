using System;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Gathering;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class StellarReleaseTests
{
    [Fact]
    public void WhenTheMissionChangesOnlyTheOriginalPlayersGearCanBePutAway()
    {
        var old = new StellarSession(36, 1319, 800, 18);
        var next = old with { Mission = 900 };
        var now = DateTime.UnixEpoch;
        var gear = new FishingGearOwnership();
        gear.Issued(FishingGear.Rod, now);
        gear.Observe(now, true, false, false);
        Assert.False(old.Active(next));
        Assert.False(old.Expired(next));
        Assert.True(old.Expired(next with { Mission = 0 }));
        Assert.False(old.Expired(next with { Mission = 0, Job = 17 }));
        Assert.False(old.Expired(next with { Mission = 0, Character = 50 }));
        Assert.True(old.SamePlace(next with { Job = 17 }));
        Assert.Equal(FishingIds.Rest, old.StowRod(next, gear, false, RodPhase.LineOut));
        Assert.Equal(0u, old.StowRod(next, gear, false, RodPhase.Busy));
        Assert.Equal(FishingIds.Quit, old.StowRod(next with { Mission = 0 }, gear, false, RodPhase.Ready));
        Assert.Equal(0u, old.StowRod(next with { Job = 17 }, gear, false, RodPhase.Ready));
        Assert.False(old.SamePlace(next with { Character = 50 }));
        Assert.False(old.SamePlace(next with { Territory = 1237 }));
        Assert.False(default(StellarSession).SamePlace(default));
        Assert.Equal(0u, old.StowRod(next with { Character = 50 }, gear, false, RodPhase.Ready));
        Assert.Equal(0u, old.StowRod(next, gear, true, RodPhase.Ready));
        gear.ManualCast(now.AddSeconds(1));
        Assert.Equal(0u, old.StowRod(next, gear, false, RodPhase.LineOut));
    }

    [Fact]
    public void A_stop_between_a_buff_and_the_first_cast_still_puts_the_rod_away()
    {
        // Chum raises the stance without a line: the game reports no fishing yet, only the gathering stance.
        var mission = new StellarSession(36, 1319, 800, 18);
        var now = DateTime.UnixEpoch;
        var gear = new FishingGearOwnership();
        Assert.Equal(0u, mission.StowRod(mission, gear, false, RodPhase.Idle));
        gear.Issued(FishingGear.Rod, now);
        gear.Observe(now.AddSeconds(1), rod: false, spear: false, gathering: true);
        Assert.Equal(FishingIds.Quit, mission.StowRod(mission, gear, false, RodPhase.Idle));
        gear.Observe(now.AddSeconds(3), rod: false, spear: false, gathering: false);
        Assert.Equal(0u, mission.StowRod(mission, gear, false, RodPhase.Idle));
    }

    [Fact]
    public void Missing_mission_data_waits_at_start_and_during_work_but_a_loaded_zero_is_expired()
    {
        var original = new StellarSession(36, 1319, 800, 18);
        var wait = new CosmicReadWait();
        var now = DateTime.UnixEpoch;
        Assert.Equal(StellarObservation.Wait, original.Observe(default, false, wait, now));
        Assert.Equal(StellarObservation.Active, original.Observe(original, true, wait, now.AddSeconds(5)));
        Assert.Equal(StellarObservation.Wait, original.Observe(default, false, wait, now.AddSeconds(60)));
        Assert.Equal(StellarObservation.Unavailable, original.Observe(default, false, wait, now.AddSeconds(122)));
        Assert.Equal(StellarObservation.Expired, original.Observe(original with { Mission = 0 }, true, wait, now.AddSeconds(123)));
        Assert.Equal(StellarObservation.Changed, original.Observe(original with { Character = 50 }, true, wait, now.AddSeconds(124)));
    }

    [Fact]
    public void A_transient_operation_mismatch_waits_without_ending_the_current_travel()
    {
        var watch = new MechEventWatch();
        var now = DateTime.UnixEpoch;
        Assert.Equal(MechObservation.Current, watch.Observe(now, true, false));
        Assert.Equal(MechObservation.Wait, watch.Observe(now.AddSeconds(1), false, false));
        Assert.Equal(MechObservation.Current, watch.Observe(now.AddSeconds(2), true, false));
        Assert.Equal(MechObservation.Wait, watch.Observe(now.AddSeconds(3), false, false));
        watch.Unreadable();
        Assert.Equal(MechObservation.Wait, watch.Observe(now.AddSeconds(40), false, false));
        Assert.Equal(MechObservation.Ended, watch.Observe(now.AddSeconds(44), false, false));
    }

    [Fact]
    public void Reusing_a_gatherer_starts_with_no_claim_to_the_previous_node()
    {
        var now = DateTimeOffset.UnixEpoch;
        var worker = new StellarGatheringSession();
        worker.Begin(new(36, 1319, 800, 16));
        worker.Opening = new GatheringInteraction(42, now);
        Assert.Equal(NodeAccess.Owned, worker.Opening.Observe(now, true, 42));

        worker.Begin(new(36, 1319, 801, 16));
        Assert.False(worker.Opening.Confirmed);
        Assert.Null(worker.Opening.PendingUntil);
        Assert.Equal(NodeAccess.Foreign, worker.Opening.Observe(now.AddSeconds(1), true, 42));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Gear_ownership_failures_report_or_abandon_two_class_work_and_leave_stellar_missions_alone(bool foreignRod)
    {
        var failure = foreignRod ? CosmicGatherFailure.ForeignRod : CosmicGatherFailure.ForeignNode;
        Assert.False(failure.InterruptsTwoClass());
        Assert.Equal(StellarResult.Report, failure.AfterTwoClassFailure(true));
        Assert.Equal(StellarResult.Abandon, failure.AfterTwoClassFailure(false));
        Assert.Equal(StellarResult.Interrupted, failure.StellarOutcome());
        Assert.Equal(StellarResult.Interrupted, CosmicGatherFailure.SessionChanged.AfterTwoClassFailure(true));
    }

    [Fact]
    public void Reusing_a_fisher_releases_the_old_rod_before_checking_the_next_mission()
    {
        var now = DateTime.UnixEpoch;
        var worker = new StellarFishingSession();
        var first = new StellarSession(36, 1319, 800, 18);
        worker.Begin(first, () => { });
        worker.Gear.Issued(FishingGear.Rod, now);
        worker.Gear.Observe(now, true, false, false);
        worker.WindingDown = true;

        var second = first with { Mission = 801 };
        var putAway = false;
        worker.Begin(second, () => putAway = worker.Gear.MayRelease(FishingGear.Rod));
        Assert.True(putAway);
        Assert.False(worker.WindingDown);
        Assert.False(worker.Gear.MayRelease(FishingGear.Rod));
        Assert.True(worker.Mission.Active(second));
        worker.Gear.Observe(now.AddSeconds(1), true, false, false);
        Assert.True(worker.Gear.Foreign);

        worker.Gear.ManualCast(now.AddSeconds(1));
        worker.Begin(first, () => { });
        worker.Gear.Observe(now.AddSeconds(2), false, false, false);
        Assert.False(worker.Gear.Foreign);
    }

    [Fact]
    public void Reusing_a_gatherer_drops_pending_node_and_reduction_cleanup_before_the_first_read()
    {
        var now = DateTimeOffset.UnixEpoch;
        var worker = new StellarGatheringSession();
        var first = new StellarSession(36, 1319, 800, 16);
        worker.Begin(first);
        worker.Opening = new GatheringInteraction(42, now);
        Assert.Equal(NodeAccess.Owned, worker.Opening.Observe(now, true, 42));
        worker.Departure = new GatheringDeparture(now, worker.Opening);
        worker.CloseReduction = true;

        worker.Begin(first with { Mission = 801 });
        Assert.Null(worker.Departure);
        Assert.False(worker.CloseReduction);
        Assert.Equal(NodeAccess.Foreign, worker.Opening.Observe(now.AddSeconds(1), true, 42));
    }

}
