using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Combat;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public sealed class HuntEngagementTests
{
    [Theory]
    [InlineData(597u)]
    [InlineData(598u)]
    [InlineData(599u)]
    public void The_log_also_reacts_to_action_status_range_and_sight_refusals(uint refusal)
    {
        Assert.Equal(HuntMove.Closer, HuntEngagement.Movement(0, refusal, false, huntingLog: true));
        Assert.Equal(HuntMove.None, HuntEngagement.Movement(42, refusal, false, huntingLog: false));
    }

    [Fact]
    public void A_struck_mark_seen_dying_during_reapproach_settles_like_a_death_in_range()
    {
        var fight = new HuntEngagement();
        fight.Select(10, true, DateTime.UnixEpoch, eligible: true);
        Assert.True(fight.WaitForLoot(HuntStep.Fight, struck: true, deathSeen: true));
        Assert.True(fight.WaitForLoot(HuntStep.Approach, struck: true, deathSeen: true));
        Assert.False(fight.WaitForLoot(HuntStep.Approach, struck: false, deathSeen: true));
        Assert.False(fight.WaitForLoot(HuntStep.Approach, struck: true, deathSeen: false));
        fight.Select(11, true, DateTime.UnixEpoch);
        Assert.False(fight.WaitForLoot(HuntStep.Approach, struck: true, deathSeen: true));
    }

    [Fact]
    public void A_stun_stops_navigation_on_the_way_out_as_well_as_during_a_fight()
    {
        Assert.True(HuntEngagement.MovingWhenStunned(HuntStep.Travel));
        Assert.True(HuntEngagement.MovingWhenStunned(HuntStep.Approach));
        Assert.True(HuntEngagement.MovingWhenStunned(HuntStep.Fight));
        Assert.False(HuntEngagement.MovingWhenStunned(HuntStep.Gear));
        Assert.False(HuntEngagement.MovingWhenStunned(HuntStep.Calm));
    }

    [Theory]
    [InlineData(562u)] // no line of sight
    [InlineData(565u)]
    [InlineData(566u)] // outside action range but still inside the movement tolerance
    public void When_no_combo_step_is_ready_only_a_position_refusal_sends_the_hunter_closer(uint code)
    {
        Assert.Equal(HuntMove.Closer, HuntEngagement.Movement(0, code, false, huntingLog: true));
        Assert.Equal(HuntMove.Closer, HuntEngagement.Movement(42, code, false, huntingLog: false));
        Assert.Equal(HuntMove.None, HuntEngagement.Movement(0, 0, false, huntingLog: true));
        Assert.Equal(HuntMove.None, HuntEngagement.Movement(0, 579, false, huntingLog: true));
        Assert.Equal(HuntMove.Stop, HuntEngagement.Movement(0, 0, true, huntingLog: true));
        Assert.Equal(HuntMove.None, HuntEngagement.Movement(0, 0, true, huntingLog: false));
        Assert.Equal(HuntMove.Stop, HuntEngagement.Movement(42, 0, true, huntingLog: false));
    }

    [Fact]
    public void Failed_and_repeated_stops_cannot_close_a_different_retainers_windows()
    {
        foreach (var step in new[] { RetainerStep.RetainerMenu, RetainerStep.Withdraw, RetainerStep.Dismiss })
        {
            Assert.Equal(RetainerCleanup.Inventory, RetainerWithdrawal.Cleanup(step, inventoryVisible: true, sameRetainer: true, ours: true));
            Assert.Equal(RetainerCleanup.None, RetainerWithdrawal.Cleanup(step, inventoryVisible: true, sameRetainer: false, ours: true));
            Assert.Equal(RetainerCleanup.None, RetainerWithdrawal.Cleanup(step, inventoryVisible: false, sameRetainer: true, ours: true));
        }
        foreach (var step in new[] { RetainerStep.Idle, RetainerStep.Travel, RetainerStep.Done, RetainerStep.Failed })
        {
            Assert.Equal(RetainerCleanup.None, RetainerWithdrawal.Cleanup(step, inventoryVisible: true, sameRetainer: true, ours: true));
            Assert.Equal(RetainerCleanup.None, RetainerWithdrawal.Cleanup(step, inventoryVisible: false, sameRetainer: false, ours: true));
        }
        Assert.Equal(RetainerCleanup.List, RetainerWithdrawal.Cleanup(RetainerStep.CloseList, inventoryVisible: false, sameRetainer: false, ours: true));
        Assert.Equal(RetainerCleanup.None, RetainerWithdrawal.Cleanup(RetainerStep.CloseList, inventoryVisible: true, sameRetainer: false, ours: true));
    }

    [Fact]
    public void Stopping_a_retainer_visit_requires_review_until_the_menu_and_transfer_are_resolved()
    {
        foreach (var step in new[] { RetainerStep.RetainerMenu, RetainerStep.Withdraw, RetainerStep.Dismiss, RetainerStep.CloseList })
            Assert.True(RetainerWithdrawal.NeedsReviewOnStop(step, false, false, ours: true));
        Assert.True(RetainerWithdrawal.NeedsReviewOnStop(RetainerStep.PickRetainer, false, true, ours: true));
        Assert.True(RetainerWithdrawal.NeedsReviewOnStop(RetainerStep.Talk, true, false, ours: true));
        Assert.True(RetainerWithdrawal.NeedsReviewOnStop(RetainerStep.Talk, false, true, ours: true));
        Assert.False(RetainerWithdrawal.NeedsReviewOnStop(RetainerStep.Talk, false, false, ours: true));
        Assert.False(RetainerWithdrawal.NeedsReviewOnStop(RetainerStep.Travel, false, false, ours: true));
        Assert.False(RetainerWithdrawal.NeedsReviewOnStop(RetainerStep.Done, false, false, ours: true));
        // The visit ended at a pause, with every window closed.
        Assert.False(RetainerWithdrawal.NeedsReviewOnStop(RetainerStep.RetainerMenu, false, false, ours: true, held: true));
    }

    /// <summary>The player opened the bell's list, and the run is stopped before it has clicked the bell or called a retainer.</summary>
    [Fact]
    public void A_retainer_list_the_player_opened_is_left_open_when_the_run_stops()
    {
        foreach (var step in new[] { RetainerStep.Talk, RetainerStep.PickRetainer, RetainerStep.CloseList })
        {
            Assert.Equal(RetainerCleanup.None, RetainerWithdrawal.Cleanup(step, inventoryVisible: false, sameRetainer: false, ours: false));
            // Nothing to finish first either: a stop that waits for the visit would end at the list again.
            Assert.False(RetainerWithdrawal.NeedsReviewOnStop(step, opening: false, listVisible: true, ours: false));
            // The same stop at a list the run opened tidies up.
            Assert.Equal(RetainerCleanup.List, RetainerWithdrawal.Cleanup(step, inventoryVisible: false, sameRetainer: false, ours: true));
            Assert.True(RetainerWithdrawal.NeedsReviewOnStop(step, opening: false, listVisible: true, ours: true));
        }
        // The second stop comes after the visit has ended, whatever the player has opened since.
        foreach (var step in new[] { RetainerStep.Idle, RetainerStep.Failed })
            Assert.Equal(RetainerCleanup.None, RetainerWithdrawal.Cleanup(step, inventoryVisible: false, sameRetainer: false, ours: true));
    }

    /// <summary>The game may let the retainer go as soon as Quit is chosen, with the farewell still up.</summary>
    [Fact]
    public void A_farewell_is_clicked_on_when_the_game_has_already_let_the_retainer_go()
    {
        Assert.True(RetainerWithdrawal.ClicksFarewell(inventoryVisible: false, active: 0));
        // A retainer is still at the bell: this visit's has its own way, and another one's talk is the player's.
        Assert.False(RetainerWithdrawal.ClicksFarewell(inventoryVisible: false, active: 7));
        // No farewell with a retainer's inventory open, and no guess while the retainers can't be read.
        Assert.False(RetainerWithdrawal.ClicksFarewell(inventoryVisible: true, active: 0));
        Assert.False(RetainerWithdrawal.ClicksFarewell(inventoryVisible: false, active: null));
    }

    [Fact]
    public void An_attack_at_handover_or_on_the_way_out_resumes_the_interrupted_trip()
    {
        var fight = new HuntEngagement();
        Assert.False(fight.LookForAttacker(HuntStep.Gear, huntingLog: false, postDrop: false));
        foreach (var step in new[] { HuntStep.Gear, HuntStep.Travel, HuntStep.Search })
        {
            Assert.True(fight.LookForAttacker(step, huntingLog: true, postDrop: false));
            fight.Select(20, true, DateTime.UnixEpoch, interrupted: step);
            Assert.Equal(step == HuntStep.Search ? HuntStep.Search : HuntStep.Gear, fight.AfterFight);
            fight.Clear();
            Assert.Equal(HuntStep.Search, fight.AfterFight);
        }
    }

    private static readonly DateTime Start = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    private static bool Rides(HuntEngagement fight, double at, HuntStep step = HuntStep.Travel, bool walking = true, bool mounted = true,
        bool attacked = true, bool hunted = false, bool pausing = false)
        => fight.RidesOn(step, walking, mounted, attacked, hunted, pausing, Start.AddSeconds(at));

    [Fact]
    public void A_mounted_trip_rides_on_past_an_attacker_for_twenty_seconds()
    {
        var fight = new HuntEngagement();
        Assert.True(Rides(fight, 0));
        Assert.True(Rides(fight, 19));
        Assert.False(Rides(fight, 20));
        Assert.False(Rides(fight, 21));
    }

    [Fact]
    public void On_foot_at_a_teleport_in_a_search_or_before_a_pause_the_attacker_comes_first()
    {
        Assert.False(Rides(new(), 0, mounted: false));
        Assert.False(Rides(new(), 0, walking: false));
        Assert.False(Rides(new(), 0, step: HuntStep.Search));
        Assert.False(Rides(new(), 0, pausing: true));
        // Nothing attacks: there is nothing to ride past.
        Assert.False(Rides(new(), 0, attacked: false));
    }

    [Fact]
    public void An_attacker_of_the_kind_being_hunted_is_fought_where_it_is()
        => Assert.False(Rides(new(), 0, hunted: true));

    [Fact]
    public void The_twenty_seconds_start_over_once_nothing_attacks_or_the_trip_is_over()
    {
        var fight = new HuntEngagement();
        Assert.True(Rides(fight, 0));
        Assert.False(Rides(fight, 15, attacked: false));
        Assert.True(Rides(fight, 16));
        Assert.True(Rides(fight, 35));
        Assert.False(Rides(fight, 36));
        Assert.False(Rides(fight, 37, step: HuntStep.Fight));
        Assert.True(Rides(fight, 60));
    }

    [Fact]
    public void A_cast_at_the_player_or_chocobo_can_confirm_aggro_in_a_target_gap_only()
    {
        Assert.True(HuntEngagement.Defends(true, true, 0, 100, 200, castTarget: 100));
        Assert.True(HuntEngagement.Defends(true, true, 0xE000_0000, 100, 200, castTarget: 200));
        Assert.False(HuntEngagement.Defends(true, true, 300, 100, 200, castTarget: 100));
        Assert.False(HuntEngagement.Defends(true, false, 0, 100, 200, castTarget: 100));
        Assert.False(HuntEngagement.Defends(false, true, 0, 100, 200, castTarget: 100));
        Assert.False(HuntEngagement.Defends(true, true, 0, 0, 0));
    }

    [Fact]
    public void Two_unrelated_attackers_take_priority_even_after_the_mark_hits_back()
    {
        var fight = new HuntEngagement();
        var start = DateTime.UnixEpoch;
        fight.Select(10, false, start, eligible: true);
        Assert.False(fight.Select(10, true, start.AddSeconds(1), eligible: true));
        Assert.True(fight.LookForAttacker(HuntStep.Fight, huntingLog: true, postDrop: false));
        Assert.False(fight.LookForAttacker(HuntStep.Fight, huntingLog: false, postDrop: false));
        Assert.True(fight.DefenceRank(20, HuntEnemy.Other) < fight.DefenceRank(10, HuntEnemy.Mark));
        Assert.Null(fight.DefenceRank(21, HuntEnemy.Excluded));
        foreach (var id in new ulong[] { 20, 30 })
        {
            Assert.True(fight.Select(id, true, start.AddSeconds(id)));
            Assert.False(fight.LookForAttacker(HuntStep.Fight, huntingLog: true, postDrop: false));
            Assert.False(fight.CountLogFight(struck: true, deathSeen: true));
            fight.Clear();
            Assert.True(fight.LookForAttacker(HuntStep.Search, huntingLog: true, postDrop: false));
        }
        Assert.True(fight.Select(10, true, start.AddMinutes(1), eligible: true));
        Assert.True(fight.CountLogFight(struck: true, deathSeen: true));
    }

    [Fact]
    public void Defence_rechecks_ownership_after_striking_and_waits_only_briefly_for_a_lost_target()
    {
        var fight = new HuntEngagement();
        var now = DateTime.UnixEpoch;
        fight.Select(20, true, now);
        HuntContact Attacker(bool attackingUs, bool noTarget, int seconds, HuntEnemy enemy = HuntEnemy.Other)
            => fight.Contact(enemy, fighting: true, attackingUs, noTarget, struck: true, now.AddSeconds(seconds));
        Assert.Equal(HuntContact.Fight, Attacker(attackingUs: true, noTarget: false, 0));
        Assert.Equal(HuntContact.Wait, Attacker(attackingUs: false, noTarget: true, 0));
        Assert.Equal(HuntContact.Leave, Attacker(attackingUs: false, noTarget: true, 2));
        Assert.Equal(HuntContact.Fight, Attacker(attackingUs: true, noTarget: false, 3));
        Assert.Equal(HuntContact.Leave, Attacker(attackingUs: false, noTarget: false, 4));
        Assert.Equal(HuntContact.Leave, Attacker(attackingUs: true, noTarget: false, 4, HuntEnemy.Excluded));
        fight.Select(10, false, now, eligible: true);
        Assert.Equal(HuntContact.Fight, fight.Contact(HuntEnemy.Mark, fighting: false, attackingUs: false, noTarget: true, struck: false, now));
        Assert.Equal(HuntContact.Leave, Attacker(attackingUs: false, noTarget: false, 0, HuntEnemy.Mark));
        Assert.Equal(HuntContact.Leave, fight.Contact(HuntEnemy.Other, fighting: false, attackingUs: false, noTarget: true, struck: false, now));
    }

    [Fact]
    public void Stun_freezes_the_fight_timer_without_changing_targets_or_resetting_the_limit()
    {
        var start = DateTime.UnixEpoch;
        var fight = new HuntEngagement();
        fight.Select(10, true, start, eligible: true);
        var stunned = start.AddSeconds(119);
        fight.Resume(stunned, stunned.AddSeconds(5));
        Assert.Equal(HuntLimit.Continue, fight.CheckLimit(start.AddSeconds(124), false, false));
        Assert.Equal(10ul, fight.Target);
        Assert.True(fight.LogTarget);
        Assert.True(fight.Defending);
        Assert.Equal(HuntLimit.Leave, fight.CheckLimit(start.AddSeconds(125), false, false));
    }

    [Fact]
    public void Dispatching_an_empty_hunt_finishes_without_a_quiet_check()
    {
        Assert.Equal(HuntStep.NoOrders, HuntGoal.FirstStep(0));
        Assert.Equal(HuntStep.Gear, HuntGoal.FirstStep(1));
    }

    [Theory]
    [InlineData(8u, false)] // Carpenter, with Machinist configured.
    [InlineData(31u, true)]
    public void An_attacker_during_the_final_check_interrupts_quiet_on_either_job(uint currentJob, bool defend)
    {
        var start = DateTime.UnixEpoch;
        var calm = new CombatCalm(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        Assert.Equal(CalmState.Waiting, calm.Check(false, start));
        Assert.Equal(defend, calm.ObserveAttacker(currentJob, combatJob: 31, hasKit: true, start.AddSeconds(4)));
        Assert.Equal(CalmState.Waiting, calm.Check(false, start.AddSeconds(6)));
        Assert.Equal(defend, calm.ObserveAttacker(currentJob, 31, true, start.AddSeconds(59)));
        Assert.True(calm.Expired(start.AddMinutes(1)));
    }

    [Fact]
    public void A_loaded_monster_130_yalms_away_is_seen_and_selected_in_a_large_area()
    {
        var seen = MobPick.OfKind(new[] { (Id: 12991u, Distance: 130), (Id: 1u, Distance: 10) },
            12991, m => m.Id, m => new MobSeen(true, false, false, m.Distance, m.Distance));
        Assert.True(MobPick.Takes(Assert.Single(seen).Seen));
        Assert.Equal("1 seen: 1 to fight", MobPick.Why(seen.Select(m => m.Seen).ToList()));
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, true)]
    public void First_strike_rechecks_demand_claim_and_defence(bool needed, bool fighting, bool defending, bool strike)
        => Assert.Equal(strike, HuntEngagement.MayStrike(needed, fighting, defending));

    [Theory]
    [InlineData(true, true, true, true, true)]
    [InlineData(true, true, true, false, false)]
    [InlineData(false, true, true, true, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(true, true, false, true, false)]
    public void Farming_a_passive_source_requires_a_live_offensive_target(bool combatant, bool alive,
        bool targetable, bool offensive, bool farm)
        => Assert.Equal(farm, new HuntCombatant(combatant, alive, targetable).Farm(offensive));

    [Fact]
    public void Crossing_range_or_promoting_the_same_target_preserves_the_limit()
    {
        var fight = new HuntEngagement();
        var start = DateTime.UnixEpoch;
        Assert.True(fight.Select(10, false, start));
        Assert.False(fight.Defending);
        Assert.False(fight.Select(10, true, start.AddSeconds(1))); // Promote without retargeting.
        Assert.True(fight.Defending);
        for (var i = 2; i < 120; i++)
            Assert.Equal(HuntLimit.Continue, fight.CheckLimit(start.AddSeconds(i), pause: true, postDrop: false));
        Assert.Equal(HuntLimit.Pause, fight.CheckLimit(start.AddSeconds(120), pause: true, postDrop: false));
        Assert.Equal(HuntLimit.Continue, fight.CheckLimit(start.AddSeconds(120), pause: true, postDrop: true));
        fight.Clear();
        Assert.True(fight.Select(10, true, start.AddSeconds(125)));
        Assert.Equal(HuntLimit.Continue, fight.CheckLimit(start.AddSeconds(126), true, false));
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(4, 0)]
    public void Dismissing_before_the_next_poll_counts_moved_stock_only_once(int left, int credited)
    {
        var sampler = new RetainerSampling();
        var now = DateTime.UnixEpoch;
        var cached = 0;
        if (sampler.Due(now, beforeDismiss: false)) cached = 4;
        var moved = RetainerWithdrawal.Confirmed(before: 4, remaining: left, bagBefore: 0, bagNow: credited);
        Assert.Equal(credited, moved);
        Assert.False(sampler.Due(now.AddMilliseconds(600), beforeDismiss: false));
        if (sampler.Due(now.AddMilliseconds(650), beforeDismiss: true)) cached = left;
        Assert.Equal(left, cached);

        var order = new Order();
        order.Add(FakeCatalog.Fang, 8);
        var plan = Planner.Build(order, new FakeCatalog(), new Dictionary<uint, int> { [FakeCatalog.Fang] = moved + cached },
            new PlannerOptions { CountOwnedTargets = true });
        var goal = new HuntGoal(moved, plan[FakeCatalog.Fang]!.Remaining);
        Assert.Equal(4, goal.Amount);
        Assert.False(goal.Met(moved));
    }

    [Theory]
    [InlineData(120, 20)]
    [InlineData(100, 0)]
    public void A_partial_withdrawal_waits_for_the_destination_stack(int bagNow, int moved)
        => Assert.Equal(moved, RetainerWithdrawal.Confirmed(100, 80, 100, bagNow));

    [Theory]
    [InlineData(true, 4, 8, 8, true)]   // Four genuinely new items after planning.
    [InlineData(false, 8, 8, 12, false)] // The order asks for four more than the eight owned.
    public void Dispatch_preserves_the_stock_policy_and_credits_new_drops(bool countOwned, int atPlan,
        int atStart, int target, bool complete)
    {
        var order = new Order();
        order.Add(FakeCatalog.Fang, countOwned ? 8 : 4);
        var plan = Planner.Build(order, new FakeCatalog(), new Dictionary<uint, int> { [FakeCatalog.Fang] = atPlan },
            new PlannerOptions { CountOwnedTargets = countOwned });
        var goal = new HuntGoal(atPlan, plan[FakeCatalog.Fang]!.Remaining);
        Assert.Equal(target, goal.Target);
        Assert.Equal(complete, goal.Met(atStart));
    }

    [Theory]
    [InlineData(100ul, true)]
    [InlineData(200ul, true)]
    [InlineData(300ul, false)]
    public void A_passive_combatant_fighting_the_character_or_companion_is_defended(ulong target, bool defend)
        => Assert.Equal(defend, HuntEngagement.Defends(true, true, target, 100, 200));

    [Theory]
    [InlineData(0, true, false, "Calm")]
    [InlineData(1, true, false, "Pause")]
    [InlineData(1, false, true, "Gear")]
    [InlineData(1, false, false, "Travel")]
    public void Crediting_items_chooses_a_pause_before_the_next_trip(int left, bool pause, bool gear, string next)
        => Assert.Equal(next, HuntGoal.AfterCredit(left, pause, gear).ToString());

    [Fact]
    public void A_defensive_fight_at_two_minutes_continues_until_the_final_drop_deadline()
    {
        var start = DateTime.UnixEpoch;
        var fight = new HuntEngagement();
        fight.Select(10, true, start);
        var calm = new CombatCalm(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        calm.Begin(start.AddSeconds(90));
        foreach (var seconds in new[] { 120, 149 })
        {
            Assert.Equal(HuntLimit.Continue, fight.CheckLimit(start.AddSeconds(seconds), false, calm.Active));
            Assert.False(calm.Expired(start.AddSeconds(seconds)));
        }
        Assert.True(calm.Expired(start.AddSeconds(150)));
    }

    [Fact]
    public void A_companion_can_be_summoned_again_after_each_successful_stance()
    {
        var attempts = new HuntAttempts();
        for (var cycle = 0; cycle < 5; cycle++)
        {
            Assert.Equal(CompanionAction.Summon, attempts.Companion(false, true, false));
            Assert.Equal(CompanionAction.Stance, attempts.Companion(true, false, false));
            Assert.Equal(CompanionAction.Continue, attempts.Companion(true, false, true));
        }
    }

    [Fact]
    public void Persistent_companion_or_mount_refusals_exhaust_the_attempts()
    {
        var companion = new HuntAttempts();
        var mount = new HuntAttempts();
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(CompanionAction.Stance, companion.Companion(summoned: true, canSummon: false, stanceSet: false));
            Assert.Equal(MountAction.Dismount, mount.Mount(mounted: true));
        }
        Assert.Equal(CompanionAction.Continue, companion.Companion(true, false, false));
        Assert.Equal(MountAction.GiveUp, mount.Mount(true));
        Assert.Equal(MountAction.Continue, mount.Mount(false));
    }

    [Fact]
    public void A_companion_that_keeps_vanishing_before_its_stance_still_runs_out_of_attempts()
    {
        var attempts = new HuntAttempts();
        var actions = 0;
        for (var i = 0; i < 20; i++)
        {
            if (attempts.Companion(false, true, false) != CompanionAction.Continue) actions++;
            if (attempts.Companion(true, false, false) != CompanionAction.Continue) actions++;
        }
        Assert.Equal(4, actions);
        Assert.Equal(CompanionAction.Continue, attempts.Companion(false, true, false));
    }

    [Fact]
    public void A_wait_is_limited_and_starts_over_once_its_reason_has_ended_or_the_step_changed()
    {
        var start = DateTime.UnixEpoch;
        var hold = new HuntHold(TimeSpan.FromMinutes(2));
        Assert.Equal(HuntWait.None, hold.Check(false, start));
        Assert.Equal(HuntWait.Waiting, hold.Check(true, start.AddSeconds(10)));
        Assert.Equal(HuntWait.Waiting, hold.Check(true, start.AddSeconds(129)));
        Assert.Equal(HuntWait.Over, hold.Check(true, start.AddSeconds(130)));

        Assert.Equal(HuntWait.None, hold.Check(false, start.AddSeconds(131)));
        Assert.Equal(HuntWait.Waiting, hold.Check(true, start.AddSeconds(132)));
        hold.Clear();
        Assert.Equal(HuntWait.Waiting, hold.Check(true, start.AddSeconds(300)));
    }

    [Fact]
    public void Low_health_holds_back_the_next_pull_for_forty_seconds_at_most()
    {
        var start = DateTime.UnixEpoch;
        var rest = new HuntRest();
        Assert.Equal(HuntPause.None, rest.Check(70, [], start));
        Assert.Equal(HuntPause.Health, rest.Check(69, [], start));
        Assert.Equal(HuntPause.Health, rest.Check(40, [], start.AddSeconds(39)));
        Assert.Equal(HuntPause.None, rest.Check(40, [], start.AddSeconds(40)));
        Assert.Equal(HuntPause.None, rest.Check(40, [], start.AddSeconds(90)));

        // Health back in between: the next low spell is waited out again.
        Assert.Equal(HuntPause.None, rest.Check(100, [], start.AddSeconds(91)));
        Assert.Equal(HuntPause.Health, rest.Check(40, [], start.AddSeconds(92)));
    }

    [Theory]
    [InlineData(100, 84, false)]
    [InlineData(100, 85, true)]
    [InlineData(99, 1, true)]
    [InlineData(100, 0, true)] // level not read
    public void At_level_100_low_health_holds_back_no_fight_with_a_monster_below_level_85(int mine, int theirs, bool waits)
        => Assert.Equal(waits ? HuntPause.Health : HuntPause.None, new HuntRest().Check(20, [], DateTime.UnixEpoch, StepRules.Outmatched(mine, theirs)));

    [Fact]
    public void Weakness_is_waited_out_before_an_outmatched_monster_too()
        => Assert.Equal(HuntPause.Weak, new HuntRest().Check(20, [43], DateTime.UnixEpoch, outmatched: true));

    [Theory]
    [InlineData(43u)] // Weakness
    [InlineData(44u)] // Brink of Death
    public void The_weakness_of_a_knock_out_holds_back_the_next_pull_until_it_wears_off(uint status)
    {
        var start = DateTime.UnixEpoch;
        var rest = new HuntRest();
        Assert.Equal(HuntPause.Weak, rest.Check(100, [48, status], start));
        Assert.Equal(HuntPause.Weak, rest.Check(100, [48, status], start.AddSeconds(119)));
        Assert.Equal(HuntPause.None, rest.Check(100, [48, status], start.AddSeconds(120)));
        Assert.Equal(HuntPause.None, new HuntRest().Check(100, [48], start));
    }

    [Theory]
    [InlineData(false, false, 0, true)]  // a monster that leaves us alone: left at once
    [InlineData(false, true, 1, false)]  // an attacker on a ledge may still come nearer
    [InlineData(false, true, 14, false)]
    [InlineData(false, true, 15, true)]
    [InlineData(true, true, 1, true)]    // the player stopped the walk
    public void No_way_to_an_attacker_ends_the_approach_only_after_some_seconds(bool byPlayer, bool attacking, int seconds, bool ends)
        => Assert.Equal(ends, HuntEngagement.NoWayEnds(byPlayer, attacking, TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void A_walk_another_plugin_took_over_is_handed_to_the_player_not_asked_for_again()
    {
        var taken = new NavFailure("Another plugin is steering.", SteeringRequest: 7);
        Assert.Equal(taken.Text, HuntEngagement.SteeredAway(asked: true, walking: false, taken));
        // Before this step's first walk the navigator still shows how an earlier trip ended, and a walk under way has no end yet.
        Assert.Null(HuntEngagement.SteeredAway(asked: false, walking: false, taken));
        Assert.Null(HuntEngagement.SteeredAway(asked: true, walking: true, taken));
        // No way there, or the player's own stop: not another plugin's doing.
        Assert.Null(HuntEngagement.SteeredAway(asked: true, walking: false, new NavFailure("No way there.")));
        Assert.Null(HuntEngagement.SteeredAway(asked: true, walking: false, new NavFailure("You moved.", ByPlayer: true)));
        Assert.Null(HuntEngagement.SteeredAway(asked: true, walking: false, null));
    }

    [Fact]
    public void A_fight_is_under_way_only_for_a_living_character_facing_an_attacker()
    {
        var start = new DateTime(2026, 1, 1);
        var fight = new HuntEngagement();
        Assert.False(fight.UnderWay(alive: true, attackerAbout: () => false));
        Assert.True(fight.UnderWay(alive: true, attackerAbout: () => true));

        fight.Select(7, defend: true, start);
        Assert.True(fight.UnderWay(alive: true, attackerAbout: () => false));
        // Knocked out: the stop goes ahead at once instead of waiting beside the character.
        Assert.False(fight.UnderWay(alive: false, attackerAbout: () => true));

        fight.Select(8, defend: false, start);
        Assert.False(fight.UnderWay(alive: true, attackerAbout: () => false));
    }
}
