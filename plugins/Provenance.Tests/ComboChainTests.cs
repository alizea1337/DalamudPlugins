using System;
using System.Numerics;
using Provenance.Core.Logic.Combat;
using Xunit;

namespace Provenance.Tests;

public class ComboChainTests
{
    // Machinist at 100: Split Shot -> Heated Split Shot, Slug Shot -> Heated Slug Shot, Clean Shot -> Heated Clean Shot.
    private static ComboStep[] Machinist(bool ready = true) =>
    [
        new(2866, 7411, 0, ready),
        new(2868, 7412, 7411, ready),
        new(2873, 7413, 7412, ready),
    ];

    // A refusal after the third in a row: where to stand. Machinist reach 20 + hitbox 0.9; melee distance 2 + 0.9.
    [Theory]
    [InlineData(565u, 4.3f, false, 3, RefusalMove.Face)]   // close and behind it: turn, don't walk into melee
    [InlineData(565u, 4.3f, false, 5, RefusalMove.Face)]
    [InlineData(565u, 4.3f, false, 6, RefusalMove.Walk)]   // still refused after facing: close in after all
    [InlineData(566u, 24f, false, 3, RefusalMove.Walk)]    // beyond reach: walk to it
    [InlineData(562u, 17f, false, 3, RefusalMove.Walk)]    // no line of sight: closer
    [InlineData(565u, 4.3f, false, 2, RefusalMove.Wait)]   // not three yet
    [InlineData(565u, 2.5f, false, 6, RefusalMove.Face)]   // already at melee distance: nothing to walk
    [InlineData(599u, 10f, false, 3, RefusalMove.Walk)]    // blocked view (action status): closer
    [InlineData(597u, 4.3f, false, 3, RefusalMove.Face)]   // range refusal inside reach: turn first
    [InlineData(565u, 2.5f, false, 12, RefusalMove.GiveUp)] // still refused right beside it: nothing nearer to try
    [InlineData(562u, 2.0f, true, 12, RefusalMove.GiveUp)]
    [InlineData(565u, 4.3f, false, 12, RefusalMove.Walk)]  // not beside it yet: closer first
    public void A_refusal_turns_first_and_walks_only_when_the_place_is_the_reason(uint status, float distance, bool melee, int refused, RefusalMove move)
        => Assert.Equal(move, ComboChain.OnRefusal(status, distance, reach: 20.9f, close: 2.9f, melee, refused).Move);

    [Fact]
    public void A_ranged_job_beyond_reach_walks_to_its_reach_not_to_melee()
    {
        Assert.Equal(19.9f, ComboChain.OnRefusal(566, 24f, 20.9f, 2.9f, melee: false, 3).To, 3);
        Assert.Equal(2.4f, ComboChain.OnRefusal(566, 5f, 3.5f, 2.9f, melee: true, 3).To, 3);
        Assert.Equal(2.4f, ComboChain.OnRefusal(562, 17f, 20.9f, 2.9f, melee: false, 3).To, 3);
        // A melee job inside its reach but short of melee distance closes in at the third refusal, as before.
        Assert.Equal(RefusalMove.Walk, ComboChain.OnRefusal(565, 3.45f, 3.5f, 2.9f, melee: true, 3).Move);
    }

    [Fact]
    public void Nothing_hurting_it_brings_a_ranged_job_to_near_range_first_and_melee_after()
    {
        // Machinist, hitbox 0.9: melee distance 2.9, near range 8.9.
        Assert.Equal(8.9f, ComboChain.UnhurtCloseIn(melee: false, distance: 19f, close: 2.9f, last: null)!.Value, 3);
        Assert.Equal(2.9f, ComboChain.UnhurtCloseIn(melee: false, distance: 8.9f, close: 2.9f, last: 8.9f)!.Value, 3);
        Assert.Null(ComboChain.UnhurtCloseIn(melee: false, distance: 2.9f, close: 2.9f, last: 2.9f));
        // Already nearer than near range: straight to melee distance.
        Assert.Equal(2.9f, ComboChain.UnhurtCloseIn(melee: false, distance: 6f, close: 2.9f, last: null)!.Value, 3);
        // A melee job: to melee distance, once.
        Assert.Equal(2.9f, ComboChain.UnhurtCloseIn(melee: true, distance: 3.5f, close: 2.9f, last: null)!.Value, 3);
        Assert.Null(ComboChain.UnhurtCloseIn(melee: true, distance: 3.2f, close: 2.9f, last: null));
    }

    // Melee reach 2.6 + hitbox 0.5; the walk ends by the distance across, the reach is measured straight.
    [Theory]
    [InlineData(3.1f, 40f, 0f, 2.1f)]    // level ground
    [InlineData(3.1f, 2.1f, 1f, 2.1f)]   // a small step: the usual walk is near enough
    [InlineData(3.1f, 2.1f, 2.5f, 1.33f)] // on a rock: 1.33 across and 2.5 up is 2.8 straight
    [InlineData(3.1f, 2.1f, -2.5f, 1.33f)] // or below a terrace edge
    [InlineData(3.1f, 2.1f, 3f, 1f)]     // never nearer than a yalm
    [InlineData(3.1f, 60f, 25f, 2.1f)]   // up a hill far away: the height here says nothing about the walk's end
    [InlineData(3.1f, 2f, 30f, 2.1f)]    // on another floor right above: no spot down here reaches it
    [InlineData(20.5f, 18f, 3f, 19.5f)]  // a ranged job hardly notices
    public void The_walk_to_a_monster_higher_or_lower_ends_near_enough_to_reach_it(float reach, float across, float up, float within)
        => Assert.Equal(within, ComboChain.WalkWithin(reach, new Vector3(5, 10, 5), new Vector3(5 + across, 10 + up, 5)), 2);

    [Theory]
    [InlineData(5, 3, true)]
    [InlineData(6, 3, false)]
    [InlineData(1, 100, true)]
    public void A_monster_more_than_two_levels_above_the_character_is_not_farmed(int monster, int character, bool allowed)
        => Assert.Equal(allowed, MobPick.LevelAllows(monster, character));

    // Owner's report 2026-12-20: a Grass Raptor 412 yalms away was walked to on foot and given up at the flat 45 s limit.
    [Theory]
    [InlineData(412f, 25f, true, false, false, true)]  // far, nothing attacking: mounted
    [InlineData(43f, 3f, true, false, false, false)]   // near: mounting costs more than it saves
    [InlineData(44f, 3f, true, false, false, true)]
    [InlineData(55f, 25f, true, false, false, false)]  // a job that shoots stops 25 yalms short: 30 to run
    [InlineData(80f, 25f, true, false, false, true)]
    [InlineData(412f, 25f, false, false, false, false)] // no mount yet (a low level), or the zone allows none: on foot
    [InlineData(412f, 25f, true, true, false, false)]  // something attacks us: on foot, straight at it
    [InlineData(412f, 25f, true, false, true, false)]  // in a fight: no mount then
    public void The_hunter_mounts_up_only_for_a_far_enemy_while_nothing_attacks(float distance, float reach, bool canMount, bool defending, bool inCombat, bool mount)
        => Assert.Equal(mount, ComboChain.MountToHunt(distance, reach, mounted: false, canMount, defending, inCombat));

    [Fact]
    public void Already_on_the_mount_it_stays_there_for_anything_over_forty_yalms_away()
    {
        Assert.True(ComboChain.MountToHunt(55, 25, mounted: true, canMount: false, defending: false, inCombat: false));
        Assert.False(ComboChain.MountToHunt(40, 25, mounted: true, canMount: false, defending: false, inCombat: false));
    }

    [Theory]
    [InlineData(55f, 60f, true, 1, true)]    // no way on foot: over there by air
    [InlineData(55f, 60f, false, 8, false)]  // still running
    [InlineData(55f, 60f, false, 12, true)]  // a way round that never gets nearer
    [InlineData(55f, 38f, false, 12, true)]  // it ran away
    [InlineData(38f, 60f, true, 1, true)]    // near by now, but under a cliff or behind a wall it would have flown over
    [InlineData(38f, 60f, false, 15, false)] // a winding way that gets there
    [InlineData(38f, 60f, false, 24, true)]
    [InlineData(38f, 38f, false, 30, false)] // near from the start: the run goes on to its own limit, as ever
    [InlineData(38f, 38f, true, 1, false)]
    public void A_run_that_leads_nowhere_is_given_up_for_the_mount(float distance, float began, bool noWay, double seconds, bool mount)
        => Assert.Equal(mount, ComboChain.MountAfterAll(distance, began, noWay, System.TimeSpan.FromSeconds(seconds), canMount: true, defending: false, inCombat: false));

    [Theory]
    [InlineData(412f, true, 62.5)]   // 1.7 s to mount, 412 yalms at 9 y/s, 15 s to spare
    [InlineData(100f, true, 45.0)]   // a short ride keeps the old limit
    [InlineData(412f, false, 45.0)]  // on foot: the old limit
    [InlineData(5000f, true, 90.0)]  // still bounded
    public void The_approach_limit_grows_with_the_ride(float distance, bool mounted, double seconds)
        => Assert.Equal(seconds, ComboChain.ApproachLimit(distance, mounted, mountSeconds: 1.7f, rideSpeed: 9f).TotalSeconds, 1);

    [Fact]
    public void With_no_combo_the_opener_comes_first() => Assert.Equal(7411u, ComboChain.Next(Machinist(), 0));

    [Fact]
    public void Each_step_continues_the_one_before()
    {
        Assert.Equal(7412u, ComboChain.Next(Machinist(), 7411));
        Assert.Equal(7413u, ComboChain.Next(Machinist(), 7412));
    }

    [Fact]
    public void After_the_last_step_the_combo_starts_again() => Assert.Equal(7411u, ComboChain.Next(Machinist(), 7413));

    [Fact]
    public void A_combo_named_by_its_base_id_still_continues()
    {
        // The game reports the base action while the sheet names the upgrade (or the other way round).
        Assert.Equal(7412u, ComboChain.Next(Machinist(), 2866));
        ComboStep[] baseNamed = [new(2866, 7411, 0, true), new(2868, 7412, 2866, true)];
        Assert.Equal(7412u, ComboChain.Next(baseNamed, 7411));
    }

    [Fact]
    public void While_the_next_step_waits_for_the_cooldown_nothing_is_pressed()
    {
        ComboStep[] steps = [new(2866, 7411, 0, true), new(2868, 7412, 7411, false), new(2873, 7413, 7412, true)];
        Assert.Equal(0u, ComboChain.Next(steps, 7411));
    }

    [Fact]
    public void A_low_level_character_uses_the_steps_it_has()
    {
        ComboStep[] steps = [new(2866, 2866, 0, true), new(2868, 2868, 2866, true)];
        Assert.Equal(2868u, ComboChain.Next(steps, 2866));
        Assert.Equal(2866u, ComboChain.Next(steps, 2868));
    }

    [Theory]
    [InlineData(7411u, true, 0u, 99, 7411u)]
    [InlineData(0u, false, 7411u, 5, 7411u)]
    [InlineData(0u, false, 7411u, 40, 0u)]
    [InlineData(7412u, false, 7411u, 5, 7411u)]
    public void The_plugin_remembers_its_own_last_weaponskill_when_the_games_combo_doesnt_read(
        uint game, bool timer, uint own, int secondsSince, uint expected)
        => Assert.Equal(expected, ComboChain.Last(game, timer, own, TimeSpan.FromSeconds(secondsSince), TimeSpan.FromSeconds(30)));

    [Fact]
    public void A_continuation_the_encounter_never_allows_gives_way_to_the_opener()
    {
        ComboStep[] steps = [new(2866, 7411, 0, true), new(2868, 7412, 7411, false)];
        Assert.Equal(0u, ComboChain.Next(steps, 7411));
        Assert.Equal(7411u, ComboChain.Next(steps, 7411, giveUpWaiting: true));
    }

    [Theory]
    [InlineData(true, 31u, 7411u, true)]
    [InlineData(false, 31u, 0u, false)]
    [InlineData(true, 19u, 0u, false)]
    public void Fallback_and_wait_survive_target_changes_but_end_on_death_or_job_change(
        bool alive, uint job, uint expected, bool stillWaiting)
    {
        var memory = new ComboMemory();
        memory.Observe(31, true);
        memory.Used(7411, T0);
        memory.GiveUpWaiting(true, T0);
        memory.Observe(job, alive);
        memory.Observe(31, true); // Raised, or changed back before using another action.
        Assert.Equal(expected, memory.Last(0, false, T0.AddSeconds(4)));
        Assert.Equal(stillWaiting, memory.GiveUpWaiting(true, T0.AddSeconds(4)));
    }

    private static readonly DateTime T0 = new(2026, 12, 5, 15, 0, 0, DateTimeKind.Utc);

    private static CombatCalm Calm()
    {
        var calm = new CombatCalm(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60));
        calm.Begin(T0);
        return calm;
    }

    [Fact]
    public void The_job_changes_only_after_five_seconds_out_of_combat()
    {
        var calm = Calm();
        Assert.Equal(CalmState.Waiting, calm.Check(true, T0.AddSeconds(1)));
        Assert.Equal(CalmState.Waiting, calm.Check(false, T0.AddSeconds(2)));
        Assert.Equal(CalmState.Waiting, calm.Check(false, T0.AddSeconds(6)));
        Assert.Equal(CalmState.Quiet, calm.Check(false, T0.AddSeconds(7)));
    }

    [Fact]
    public void A_fight_in_between_restarts_the_quiet_time()
    {
        var calm = Calm();
        Assert.Equal(CalmState.Waiting, calm.Check(false, T0.AddSeconds(1)));
        Assert.Equal(CalmState.Waiting, calm.Check(false, T0.AddSeconds(5)));
        calm.Interrupted(T0.AddSeconds(5)); // an attacker, fought off without the calm check seeing the combat flag
        Assert.Equal(CalmState.Waiting, calm.Check(false, T0.AddSeconds(7)));
        Assert.Equal(CalmState.Waiting, calm.Check(false, T0.AddSeconds(11)));
        Assert.Equal(CalmState.Quiet, calm.Check(false, T0.AddSeconds(12)));
    }

    [Fact]
    public void Combat_seen_after_a_busy_spell_reports_the_combat_timeout()
    {
        var calm = Calm();
        calm.Begin(T0);
        calm.Interrupted(T0.AddSeconds(10), CalmInterruption.Unobserved); // an event scene during the fight
        calm.Observe(inCombat: true, T0.AddSeconds(15));                 // the scene ends, the fight goes on
        Assert.True(calm.Expired(T0.AddSeconds(61)));
        Assert.StartsWith("Still in combat", calm.TimeoutReason);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, CalmInterruption.Unobserved, CalmInterruption.Unobserved)]
    [InlineData(CalmInterruption.Unobserved, null, CalmInterruption.Unobserved)]
    [InlineData(CalmInterruption.Knockout, CalmInterruption.Unobserved, CalmInterruption.Knockout)]
    [InlineData(CalmInterruption.Duty, CalmInterruption.Unobserved, CalmInterruption.Duty)]
    [InlineData(CalmInterruption.Unobserved, CalmInterruption.Duty, CalmInterruption.Duty)]
    [InlineData(null, CalmInterruption.Knockout, CalmInterruption.Knockout)]
    public void A_deadline_check_is_classified_once_with_knockouts_and_duties_first(
        CalmInterruption? seen, CalmInterruption? reported, CalmInterruption? expected)
        => Assert.Equal(expected, CombatCalm.Classify(seen, reported));

    [Fact]
    public void A_busy_scene_during_combat_through_the_deadline_keeps_the_busy_reason()
    {
        var calm = Calm();
        calm.Begin(T0);
        for (var s = 10; s <= 61; s++)
        {
            // Each frame the caller reports the scene: the check is Unobserved, so combat is not observed meanwhile.
            if (CombatCalm.Classify(null, CalmInterruption.Unobserved) is { } why) calm.Interrupted(T0.AddSeconds(s), why);
            else calm.Observe(inCombat: true, T0.AddSeconds(s));
        }
        Assert.True(calm.Expired(T0.AddSeconds(61)));
        Assert.StartsWith("Could not confirm five quiet seconds after the last drop while the game was busy", calm.TimeoutReason);
    }

    [Fact]
    public void A_busy_spell_that_lasts_to_the_deadline_keeps_its_own_reason()
    {
        var calm = Calm();
        calm.Begin(T0);
        calm.Observe(inCombat: false, T0.AddSeconds(5));
        calm.Interrupted(T0.AddSeconds(10), CalmInterruption.Unobserved);
        Assert.True(calm.Expired(T0.AddSeconds(61)));
        Assert.StartsWith("Could not confirm five quiet seconds", calm.TimeoutReason);
    }

    [Fact]
    public void Losing_a_drop_before_credit_returns_to_farming_and_cancels_the_old_deadline()
    {
        var goal = new HuntGoal(4, 2);
        var calm = new CombatCalm(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        calm.ObserveDrops(goal.Met(5), T0);
        Assert.False(calm.Active);
        calm.ObserveDrops(goal.Met(6), T0.AddSeconds(1));
        Assert.True(calm.Active);
        calm.ObserveDrops(goal.Met(5), T0.AddSeconds(50));
        Assert.False(calm.Active);
        Assert.False(calm.Expired(T0.AddSeconds(61)));

        var replacement = T0.AddMinutes(2);
        calm.ObserveDrops(goal.Met(6), replacement);
        Assert.Equal(CalmState.Waiting, calm.Check(true, replacement.AddSeconds(59)));
        Assert.Equal(CalmState.TimedOut, calm.Check(true, replacement.AddMinutes(1)));
    }

    [Fact]
    public void Observing_full_bags_during_defence_never_moves_the_deadline()
    {
        var calm = Calm();
        calm.Begin(T0.AddSeconds(50));
        Assert.Equal(CalmState.TimedOut, calm.Check(true, T0.AddMinutes(1)));
    }

    [Fact]
    public void An_acknowledged_pause_ends_the_old_window_and_resume_needs_fresh_quiet()
    {
        var calm = Calm();
        calm.Check(false, T0);
        Assert.Equal(CalmState.Quiet, calm.Check(false, T0.AddSeconds(5)));
        calm.Reset();
        var resume = T0.AddMinutes(2);
        calm.Begin(resume);
        Assert.Equal(CalmState.Waiting, calm.Check(false, resume));
        Assert.Equal(CalmState.Quiet, calm.Check(false, resume.AddSeconds(5)));
        Assert.Equal(CalmState.Waiting, calm.Check(true, resume.AddSeconds(6)));
        Assert.Equal(CalmState.Waiting, calm.Check(false, resume.AddSeconds(7)));
    }

    [Theory]
    [InlineData(true, CalmState.Paused)]
    [InlineData(false, CalmState.Quiet)]
    public void Published_quiet_can_pause_or_be_revoked_on_the_dispatch_frame(bool pause, CalmState safe)
    {
        var calm = Calm();
        calm.Check(false, T0);
        Assert.Equal(CalmState.Quiet, calm.Check(false, T0.AddSeconds(5)));
        Assert.Equal(CalmState.Waiting, calm.Check(true, T0.AddSeconds(5.2), pause));
        Assert.Equal(CalmState.Waiting, calm.Check(false, T0.AddSeconds(6), pause));
        Assert.Equal(safe, calm.Check(false, T0.AddSeconds(11), pause));
        Assert.Equal(!pause, calm.Active);
    }

    [Fact]
    public void A_pause_pressed_after_done_is_acknowledged_on_the_next_frame()
    {
        var calm = Calm();
        calm.Check(false, T0);
        Assert.Equal(CalmState.Quiet, calm.Check(false, T0.AddSeconds(5)));
        Assert.Equal(CalmState.Paused, calm.Check(false, T0.AddSeconds(5.1), true));
        Assert.False(calm.Active);
    }

    [Fact]
    public void Quiet_at_59_8_seconds_is_still_safe_to_consume_at_60_2()
    {
        var calm = Calm();
        calm.Check(false, T0.AddSeconds(54.8));
        Assert.Equal(CalmState.Quiet, calm.Check(false, T0.AddSeconds(59.8)));
        Assert.False(calm.Expired(T0.AddSeconds(60.2)));
        Assert.Equal(CalmState.Quiet, calm.Check(false, T0.AddSeconds(60.2)));

        // An attacker before handoff opens a fresh minute, once.
        Assert.Equal(CalmState.Waiting, calm.Check(true, T0.AddSeconds(61)));
        Assert.Equal(CalmState.Waiting, calm.Check(true, T0.AddSeconds(120.9)));
        Assert.Equal(CalmState.TimedOut, calm.Check(true, T0.AddSeconds(121)));
    }

    [Theory]
    [InlineData(CalmInterruption.Duty)]
    [InlineData(CalmInterruption.Knockout)]
    public void A_suspension_after_published_quiet_gives_an_active_fight_a_fresh_minute(CalmInterruption why)
    {
        var calm = Calm();
        calm.Check(false, T0);
        Assert.Equal(CalmState.Quiet, calm.Check(false, T0.AddSeconds(5)));
        var interrupted = T0.AddMinutes(2);
        calm.Interrupted(interrupted, why);
        var returned = interrupted.AddMinutes(2);
        Assert.False(calm.Expired(returned));
        calm.Begin(returned); // The hunter can resume in Approach or Fight before it reaches its calm step.
        Assert.False(calm.Expired(returned.AddSeconds(59)));
        Assert.True(calm.Expired(returned.AddMinutes(1)));
        Assert.Equal(CalmState.TimedOut, calm.Check(true, returned.AddMinutes(1)));
        Assert.Contains("Still in combat", calm.TimeoutReason);
    }

    [Theory]
    [InlineData(CalmInterruption.Duty, 180)]
    [InlineData(CalmInterruption.Knockout, 90)]
    public void Returning_from_a_duty_or_raise_during_the_quiet_wait_requires_five_fresh_seconds(
        CalmInterruption why, int secondsAway)
    {
        var calm = Calm();
        Assert.Equal(CalmState.Waiting, calm.Check(false, T0));
        var interrupted = T0.AddSeconds(4);
        calm.Interrupted(interrupted, why);
        var returned = interrupted.AddSeconds(secondsAway);
        calm.Interrupted(returned.AddMilliseconds(-1), why);
        Assert.True(calm.Active);
        Assert.False(calm.Expired(returned));
        Assert.Equal(CalmState.Waiting, calm.Check(false, returned));
        Assert.Equal(CalmState.Waiting, calm.Check(false, returned.AddMilliseconds(4999)));
        Assert.Equal(CalmState.Quiet, calm.Check(false, returned.AddSeconds(5)));
    }

    [Fact]
    public void The_limit_is_a_timeout_not_a_quiet_finish_and_fights_dont_extend_it()
    {
        var calm = Calm();
        calm.Interrupted(T0.AddSeconds(5));
        Assert.Equal(CalmState.Waiting, calm.Check(true, T0.AddSeconds(59)));
        Assert.False(calm.Expired(T0.AddSeconds(59)));
        Assert.Equal(CalmState.TimedOut, calm.Check(true, T0.AddSeconds(60)));
        Assert.True(calm.Expired(T0.AddSeconds(60)));
    }
}

public class MobPickTests
{
    [Fact]
    public void An_attackable_monster_outside_an_inaccurate_saved_area_is_a_valid_fallback()
    {
        var seen = new[] { (Npc: "distant", Seen: new MobSeen(true, false, false, 300, 100)) };
        Assert.Equal("distant", Assert.Single(MobPick.Ranked(seen, radius: 10)));
    }

    [Fact]
    public void Local_targets_are_preferred_and_the_nearest_local_target_is_first()
    {
        var seen = new[] {
            (Npc: "distant", Seen: new MobSeen(true, false, false, 300, 60)),
            (Npc: "by spawn", Seen: new MobSeen(true, false, false, 40, 90)),
            (Npc: "by character", Seen: new MobSeen(true, false, false, 300, 30))
        };
        Assert.Equal(["by character", "by spawn", "distant"], MobPick.Ranked(seen, radius: 10));
    }

    [Fact]
    public void Busy_given_up_or_unattackable_monsters_dont_count()
    {
        Assert.False(MobPick.Takes(new MobSeen(true, true, false, 5, 5)));
        Assert.False(MobPick.Takes(new MobSeen(true, false, true, 5, 5)));
        Assert.False(MobPick.Takes(new MobSeen(false, false, false, 5, 5)));
    }

    [Fact]
    public void A_monster_belonging_to_a_FATE_is_never_farmed()
    {
        Assert.False(MobPick.Takes(new MobSeen(true, false, false, 5, 5, InFate: true)));
        var seen = new[] { (Npc: "fate", Seen: new MobSeen(true, false, false, 5, 5, InFate: true)) };
        Assert.Empty(MobPick.Ranked(seen, 30));
        Assert.Equal("1 seen: 1 in a FATE", MobPick.Why([seen[0].Seen]));
    }

    [Fact]
    public void A_monster_of_too_high_a_level_is_refused_with_its_own_reason()
    {
        var seen = new[] { (Npc: "high", Seen: new MobSeen(true, false, false, 5, 5, TooHigh: true)) };
        Assert.False(MobPick.Takes(seen[0].Seen));
        Assert.Empty(MobPick.Ranked(seen, 30));
        Assert.Equal("1 seen: 1 too high a level", MobPick.Why([seen[0].Seen]));
    }

    [Fact]
    public void The_reason_counts_every_monster_seen()
    {
        MobSeen[] seen = [new(true, true, false, 5, 5), new(true, false, false, 300, 100), new(true, false, false, 300, 100), new(false, false, false, 5, 5)];
        Assert.Equal("4 seen: 2 to fight, 1 in a fight, 1 not attackable", MobPick.Why(seen));
        Assert.Equal("", MobPick.Why([]));
    }
}
