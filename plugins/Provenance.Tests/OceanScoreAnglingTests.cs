using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Gathering;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Spectral-current scoring with the community table (findings F1, F3-F6): which bites get a multi-hook, the Indigo combo,
/// the Ruby Prize Catch method, Patience II without Double Hook, and the cast out when a current ends.
/// </summary>
public class OceanScoreAnglingTests
{
    private const uint Krill = 29715;
    private const uint A = 1001, B = 1002, C = 1003, D = 1004;

    // A: the target ("!", 5-8 s); B: another "!" at 2-4.5 s; C: a backup ("!!", 6-10 s); D: another "!!" at 2-5 s.
    private static readonly OceanFishFacts[] Pool =
    [
        Facts(A, Tug.Weak, HookSet.Precise, 5, 8, 200, 4, 7),
        Facts(B, Tug.Weak, HookSet.Precise, 2, 4.5, 60, 2, 3),
        Facts(C, Tug.Strong, HookSet.Powerful, 6, 10, 150, 2, 3),
        Facts(D, Tug.Strong, HookSet.Powerful, 2, 5, 50, 2, 3),
    ];

    private static readonly HashSet<uint> AllLearned =
    [
        FishingIds.DoubleHook, FishingIds.TripleHook, FishingIds.IdenticalCast, FishingIds.PrizeCatch, FishingIds.ThaliaksFavor,
        FishingIds.Patience, FishingIds.PatienceII, FishingIds.PrecisionHookset, FishingIds.PowerfulHookset, FishingIds.Mooch,
    ];

    private static readonly Cordial HiCordial = new(12669, false, 400, 180);

    private static OceanFishFacts Facts(uint id, Tug tug, HookSet hookset, double from, double until, int points, int dh, int th)
        => new(id, OceanRegion.Indigo, "Test", OceanFishFlags.None, true, VoyageTime.Always, points, new OceanYield(dh, dh), new OceanYield(th, th), tug, hookset,
            new Dictionary<uint, (double, double)> { [Krill] = (from, until) });

    private static OceanScorePlan Score(OceanScoreMode mode) => new(mode, Krill,
    [
        new OceanScoreTarget(A, Tug.Weak, 200, 4, 7, 1, 1400, true),
        new OceanScoreTarget(C, Tug.Strong, 150, 2, 3, 1, 450, false),
    ], Pool);

    private static readonly FishInfo Target = MissionCatch.AnyFishInfo(Krill) with
    {
        ItemId = A, Ocean = true, Tug = Tug.Weak, HookSet = HookSet.Precise, BiteSeconds = (2, 30),
    };

    private static (OceanAngling Ocean, CatchPlan Plan) Current(OceanScoreMode mode, double left = 100, IReadOnlySet<uint>? learned = null,
        List<string>? trace = null)
    {
        var ocean = new OceanAngling(false, true, Tug.Weak, score: Score(mode), currentLeft: () => left, trace: trace == null ? null : trace.Add);
        var request = new CatchRequest(Target, Krill, [], _ => null, learned ?? AllLearned, 1100, []);
        return (ocean, ocean.Plan(request));
    }

    private static Dictionary<uint, (double, int)> Status(params (uint Id, int Stacks)[] statuses)
        => statuses.ToDictionary(s => s.Id, s => (60.0, s.Stacks));

    private static RodSnapshot Bite(Tug tug, double seconds, int gp, int art = 0, bool cordial = false, uint identical = 0,
        params uint[] statuses) => new()
    {
        Phase = RodPhase.Bite, Cast = new RodCast(CastContext.Tackle(false), IdenticalFish: identical), SinceCast = seconds, Tug = tug,
        Gp = gp, MaxGp = 1100, Ready = _ => true, Left = 1, Bait = Krill,
        Statuses = Status(statuses.Select(s => (s, 0)).Append((FishingIds.AnglersArt, art)).ToArray()),
        Cordials = cordial ? [HiCordial] : [],
    };

    private static RodSnapshot Between(int gp, int art = 0, bool cordial = false, uint justCaught = 0, params uint[] statuses) => new()
    {
        Phase = RodPhase.Ready, Bait = Krill, BaitCount = _ => 9, Gp = gp, MaxGp = 1100, Ready = _ => true, Left = 1,
        JustCaught = justCaught != 0, LastCatch = justCaught, CanIdenticalCast = justCaught != 0,
        Statuses = Status(statuses.Select(s => (s, 0)).Append((FishingIds.AnglersArt, art)).ToArray()),
        Cordials = cordial ? [HiCordial] : [],
    };

    // ------------------------------------------------------------------ F1 and F4: the bite

    [Theory]
    // Reachable GP 1,100 + 150 (3 Angler's Art) + 400 (a cordial) = 1,650: Double Hook to start the combo.
    [InlineData(1100, 3, true, FishingIds.DoubleHook)]
    // 1,550 can't pay for Double Hook, Identical Cast, Prize Catch and Triple Hook: Triple Hook at 700.
    [InlineData(1000, 3, true, FishingIds.TripleHook)]
    [InlineData(600, 0, false, FishingIds.DoubleHook)]
    [InlineData(300, 0, false, FishingIds.Hook)]
    public void The_target_starts_the_combo_when_its_GP_is_reachable_else_the_best_affordable_hook(int gp, int art, bool cordial, uint action)
    {
        var (ocean, plan) = Current(OceanScoreMode.Combo);
        Assert.Equal(new RodMove(RodMoveKind.Hook, action, A), ocean.Next(plan, Bite(Tug.Weak, 6, gp, art, cordial)));
    }

    [Fact]
    public void A_bite_two_fish_could_be_is_caught_with_a_plain_hook_and_logged()
    {
        var trace = new List<string>();
        var (ocean, plan) = Current(OceanScoreMode.Combo, trace: trace);
        // 4.75 s: A's window (5-8 s) and B's (2-4.5 s), each widened by 0.3 s, both hold it.
        var move = ocean.Next(plan, Bite(Tug.Weak, 4.75, 1100, 9, true));
        Assert.Equal(RodMoveKind.Hook, move.Kind);
        Assert.Equal(FishingIds.Hook, move.Id);
        Assert.Contains(trace, t => t.Contains("SeveralFit") && t.Contains("1001") && t.Contains("1002"));
        // The fish data's own window (2-30 s) no longer decides: a "!" at 20 s is no fish on Krill here.
        Assert.Equal(FishingIds.Hook, ocean.Next(plan, Bite(Tug.Weak, 20, 1100, 9, true)).Id);
    }

    [Theory]
    [InlineData(800, FishingIds.TripleHook)]
    [InlineData(500, FishingIds.DoubleHook)]
    public void The_identical_cast_bite_is_the_target_whenever_it_bites(int gp, uint action)
    {
        var (ocean, plan) = Current(OceanScoreMode.Combo);
        var move = ocean.Next(plan, Bite(Tug.Weak, 15, gp, identical: A, statuses: [FishingIds.IdenticalCastStatus, FishingIds.PrizeCatchStatus]));
        Assert.Equal(new RodMove(RodMoveKind.Hook, action, A), move);
    }

    // ------------------------------------------------------------------ F3: backups and the reserve

    [Theory]
    // A backup's multi-hook leaves the combo's 1,650 GP: none with 100 s left, everything in the last 40 s.
    [InlineData(100, FishingIds.Hook)]
    // Half the reserve left at 65 s: 900 GP + 150 + 400 - 825 pays for Double Hook, not Triple Hook.
    [InlineData(65, FishingIds.DoubleHook)]
    [InlineData(30, FishingIds.TripleHook)]
    public void A_backup_gets_a_multi_hook_only_with_GP_beyond_a_reserve_that_shrinks_with_the_time_left(double left, uint action)
    {
        var (ocean, plan) = Current(OceanScoreMode.Combo, left);
        Assert.Equal(new RodMove(RodMoveKind.Hook, action, C), ocean.Next(plan, Bite(Tug.Strong, 7, 900, 3, true)));
    }

    [Fact]
    public void The_reserve_shrinks_linearly_between_ninety_and_forty_seconds()
    {
        Assert.Equal(1650, OceanAngling.Reserve(OceanScoreMode.Combo, 120));
        Assert.Equal(825, OceanAngling.Reserve(OceanScoreMode.Combo, 65));
        Assert.Equal(0, OceanAngling.Reserve(OceanScoreMode.Combo, 40));
        Assert.Equal(900, OceanAngling.Reserve(OceanScoreMode.Prize, 90));
    }

    // ------------------------------------------------------------------ F4 and F6: the combo between casts

    [Fact]
    public void After_the_target_identical_cast_then_prize_catch_if_the_cast_can_go_out_before_the_current_ends()
    {
        var (ocean, plan) = Current(OceanScoreMode.Combo);
        // Thaliak's Favor tops up first; then 750 GP is enough for Identical Cast and a Double Hook at least.
        Assert.Equal(FishingIds.ThaliaksFavor, ocean.Next(plan, Between(750, 6, true, justCaught: A)).Id);
        Assert.Equal(FishingIds.IdenticalCast, ocean.Next(plan, Between(750, justCaught: A)).Id);
        Assert.Equal(RodMoveKind.Cast, ocean.Next(plan, Between(700, justCaught: A)).Kind);
        Assert.Equal(FishingIds.PrizeCatch, ocean.Next(plan, Between(900, 0, false, statuses: FishingIds.IdenticalCastStatus)).Id);
        // A backup just caught isn't repeated.
        Assert.Equal(RodMoveKind.Cast, ocean.Next(plan, Between(750, justCaught: C)).Kind);
        var (late, latePlan) = Current(OceanScoreMode.Combo, left: 5);
        Assert.Equal(RodMoveKind.Cast, late.Next(latePlan, Between(750, justCaught: A)).Kind);
        var (last, lastPlan) = Current(OceanScoreMode.Combo, left: 3);
        Assert.Equal(RodMoveKind.Cast, last.Next(lastPlan, Between(900, 0, false, statuses: FishingIds.IdenticalCastStatus)).Kind);
    }

    [Fact]
    public void The_combo_keeps_GP_for_its_steps()
    {
        var (ocean, plan) = Current(OceanScoreMode.Combo);
        // Triple Hook's 700: a higher target would drink the cordial into the GP cap right after the Double Hook.
        Assert.Equal(700, plan.Buffs.GpTarget);
        Assert.True(plan.Buffs.ThaliaksFavor);
        Assert.True(plan.Buffs.Cordials);
        Assert.False(plan.Buffs.Chum);
        // Prize Catch only when Triple Hook stays affordable after it (900 reachable).
        Assert.Equal(RodMoveKind.Cast, ocean.Next(plan, Between(850, 0, false, statuses: FishingIds.IdenticalCastStatus)).Kind);
    }

    // ------------------------------------------------------------------ F3: the Ruby method

    [Fact]
    public void Ruby_keeps_prize_catch_up_lets_other_bites_go_and_triple_hooks_the_target()
    {
        var (ocean, plan) = Current(OceanScoreMode.Prize);
        Assert.Equal(900, plan.Buffs.GpTarget);
        Assert.Equal(FishingIds.PrizeCatch, ocean.Next(plan, Between(900)).Id);
        Assert.Equal(RodMoveKind.Cast, ocean.Next(plan, Between(800)).Kind);
        var prize = FishingIds.PrizeCatchStatus;
        Assert.Equal(new RodMove(RodMoveKind.Hook, FishingIds.TripleHook, A), ocean.Next(plan, Bite(Tug.Weak, 6, 700, statuses: prize)));
        // Not a target worth Prize Catch, or no telling: let it go (after a human delay).
        Assert.Equal(RodMove.RestBite(), ocean.Next(plan, Bite(Tug.Strong, 7, 700, statuses: prize)));
        Assert.Equal(RodMove.RestBite(), ocean.Next(plan, Bite(Tug.Weak, 4.75, 700, statuses: prize)));
        // Without Prize Catch up everything is caught.
        Assert.Equal(RodMoveKind.Hook, ocean.Next(plan, Bite(Tug.Strong, 3, 100)).Kind);
        // In the current's last seconds a new cast may not go out: keep the catch.
        var (late, latePlan) = Current(OceanScoreMode.Prize, left: 4);
        Assert.Equal(RodMoveKind.Hook, late.Next(latePlan, Bite(Tug.Strong, 7, 700, statuses: prize)).Kind);
        Assert.Equal(RodMoveKind.Cast, late.Next(latePlan, Between(900)).Kind);
    }

    // ------------------------------------------------------------------ F5: Patience II without Double Hook

    [Fact]
    public void Without_double_hook_patience_two_and_each_fishs_own_hookset()
    {
        var learned = new HashSet<uint> { FishingIds.Patience, FishingIds.PatienceII, FishingIds.PrecisionHookset, FishingIds.PowerfulHookset,
            FishingIds.ThaliaksFavor };
        var (ocean, plan) = Current(OceanScoreMode.Combo, learned: learned);
        Assert.True(plan.Buffs.PatienceOnTackle);
        Assert.Equal(610, plan.Buffs.GpTarget);
        Assert.Equal(FishingIds.PatienceII, ocean.Next(plan, Between(700)).Id);
        var fortune = FishingIds.AnglersFortune;
        Assert.Equal(FishingIds.PrecisionHookset, ocean.Next(plan, Bite(Tug.Weak, 6, 120, statuses: fortune)).Id);
        Assert.Equal(FishingIds.PowerfulHookset, ocean.Next(plan, Bite(Tug.Strong, 3, 120, statuses: fortune)).Id);
        // A "!!!" Precision fish (the guide's list) gets Precision Hookset, not the "strong pull, powerful" guess.
        var legend = Facts(D + 1, Tug.Legendary, HookSet.Precise, 12, 15, 100, 2, 3);
        var odd = new OceanAngling(false, true, Tug.Weak, score: Score(OceanScoreMode.Combo) with { Pool = [.. Pool, legend] }, currentLeft: () => 100);
        var oddPlan = odd.Plan(new CatchRequest(Target, Krill, [], _ => null, learned, 1100, []));
        Assert.Equal(FishingIds.PrecisionHookset, odd.Next(oddPlan, Bite(Tug.Legendary, 13, 120, statuses: fortune)).Id);
        // Below 700 maximum GP Patience II doesn't pay (the research's level 60-64 run): plain Patience, the guide's fallback.
        var low = ocean.Plan(new CatchRequest(Target, Krill, [], _ => null, learned, 650, []));
        Assert.True(low.Buffs.PatienceOnTackle);
        Assert.Equal([FishingIds.Patience], low.Buffs.Patience);
        Assert.Equal(250, low.Buffs.GpTarget);
        Assert.Equal(FishingIds.Patience, ocean.Next(low, Between(300)).Id);
        Assert.Equal(FishingIds.PrecisionHookset, ocean.Next(low, Bite(Tug.Weak, 6, 60, statuses: fortune)).Id);
        // Too little GP for Patience and its hookset: none.
        Assert.False(ocean.Plan(new CatchRequest(Target, Krill, [], _ => null, learned, 240, [])).Buffs.PatienceOnTackle);
    }

    // ------------------------------------------------------------------ nothing to tell apart, the line out

    [Fact]
    public void With_no_target_to_tell_apart_no_gp_is_raised()
    {
        var empty = new OceanAngling(false, true, Tug.Weak, score: Score(OceanScoreMode.Combo) with { Targets = [] }, currentLeft: () => 100);
        var plan = empty.Plan(new CatchRequest(Target, Krill, [], _ => null, AllLearned, 1100, [], UseCordials: true));
        Assert.Equal(0, plan.Buffs.GpTarget);
        Assert.False(plan.Buffs.Cordials);
        Assert.False(plan.Buffs.ThaliaksFavor);
        Assert.Equal(RodMoveKind.Cast, empty.Next(plan, Between(400, 3, true)).Kind);
    }

    [Fact]
    public void Catching_everything_raises_no_gp_and_keeps_none_back()
    {
        var all = new OceanAngling(false, true, Tug.Weak, score: new OceanScorePlan(OceanScoreMode.CatchAll, Krill, [], Pool), currentLeft: () => 100);
        var plan = all.Plan(new CatchRequest(Target, Krill, [], _ => null, AllLearned, 1100, [], UseCordials: true));
        Assert.Equal(0, plan.Buffs.GpTarget);
        Assert.False(plan.Buffs.Cordials);
        Assert.Equal(RodMoveKind.Cast, all.Next(plan, Between(1100, 3, true, justCaught: A, FishingIds.IdenticalCastStatus)).Kind);
        // Prize Catch left up from a Ruby stop lets nothing go.
        Assert.Equal(new RodMove(RodMoveKind.Hook, FishingIds.Hook, A), all.Next(plan, Bite(Tug.Weak, 6, 1100, statuses: FishingIds.PrizeCatchStatus)));
        Assert.Equal(0, OceanAngling.Reserve(OceanScoreMode.CatchAll, 120));
    }

    [Fact]
    public void The_line_stays_out_past_the_targets_window_for_any_fish_that_scores()
    {
        var (ocean, plan) = Current(OceanScoreMode.Combo);
        var lineOut = Between(1100) with { Phase = RodPhase.LineOut, Cast = new RodCast(CastContext.Tackle(false)), SinceCast = 40 };
        Assert.Equal(RodMoveKind.Rest, CatchDecider.Next(plan, lineOut).Kind);
        Assert.Equal(RodMoveKind.Wait, ocean.Next(plan, lineOut).Kind);
    }

    // ------------------------------------------------------------------ F6: the cast out as the current ends

    [Theory]
    [InlineData(10.0, RodPhase.LineOut, OceanRodStep.Fish)]
    [InlineData(10.0, RodPhase.CastingOut, OceanRodStep.Fish)]
    [InlineData(10.0, RodPhase.Ready, OceanRodStep.Begin)]
    [InlineData(50.0, RodPhase.LineOut, OceanRodStep.ReelIn)]
    public void The_cast_out_when_the_current_ends_resolves_within_a_bound(double endedAgo, RodPhase phase, OceanRodStep step)
    {
        Assert.Equal(step, OceanAngling.AtStop(270, true, true, phase, currentEndedAgo: endedAgo));
        // Any other change of preset still reels in.
        Assert.Equal(phase is RodPhase.Ready ? OceanRodStep.Begin : OceanRodStep.ReelIn, OceanAngling.AtStop(270, true, true, phase));
    }

    [Theory]
    [InlineData(0.0, 400, 120.0)]
    [InlineData(100.0, 400, 20.0)]
    [InlineData(0.0, 90, 60.0)]
    [InlineData(150.0, 400, 30.0)]
    [InlineData(185.0, 400, 0.0)]
    // Joined part-way: the start is unknown, so the full two minutes (capped by the stop) are assumed.
    [InlineData(null, 400, 120.0)]
    // Still on after two minutes: extended to three.
    [InlineData(130.0, 400, 50.0)]
    // Just past two minutes the flag may still be on for a frame as a normal current ends: nothing left yet.
    [InlineData(121.0, 400, 0.0)]
    public void The_current_lasts_two_minutes_and_ends_with_the_stops_last_thirty_seconds(double? since, int stopLeft, double left)
    {
        Assert.Equal(left, OceanAngling.CurrentSecondsLeft(since, stopLeft));
        Assert.Equal(0, OceanAngling.CurrentSecondsLeft(since, stopLeft, spectralNow: false));
    }

    [Fact]
    public void With_the_fishing_buffs_off_nothing_is_spent_and_nothing_let_go()
    {
        var ocean = new OceanAngling(false, true, Tug.Weak, score: Score(OceanScoreMode.Prize), currentLeft: () => 100);
        var plan = ocean.Plan(new CatchRequest(Target, Krill, [], _ => null, AllLearned, 1100, [], UseBuffs: false));
        Assert.Equal(FishingIds.Hook, ocean.Next(plan, Bite(Tug.Weak, 6, 1100, 9, true)).Id);
        Assert.Equal(RodMoveKind.Hook, ocean.Next(plan, Bite(Tug.Strong, 7, 1100, statuses: FishingIds.PrizeCatchStatus)).Kind);
        Assert.Equal(RodMoveKind.Cast, ocean.Next(plan, Between(1100)).Kind);
    }

    [Fact]
    public void Under_patience_or_on_another_bait_no_multi_hook()
    {
        var (ocean, plan) = Current(OceanScoreMode.Combo);
        // Patience left up from a mooch: multi-hooks fail under it, so the fish's own hookset.
        Assert.Equal(FishingIds.PrecisionHookset, ocean.Next(plan, Bite(Tug.Weak, 6, 1100, statuses: FishingIds.AnglersFortune)).Id);
        // The windows are Krill's: a cast with another bait, or a mooch, is caught plainly.
        Assert.Equal(FishingIds.Hook, ocean.Next(plan, Bite(Tug.Weak, 6, 1100) with { Bait = 29714 }).Id);
        Assert.Equal(FishingIds.Hook, ocean.Next(plan, Bite(Tug.Weak, 6, 1100) with { Cast = new RodCast(new CastContext(B, false)) }).Id);
        // An Identical Cast bite with another tug isn't the fish it was used on.
        Assert.Equal(FishingIds.Hook, ocean.Next(plan, Bite(Tug.Strong, 3, 900, identical: A)).Id);
    }

    [Fact]
    public void An_identical_cast_bite_with_no_tug_read_keeps_its_multi_hook()
    {
        var (ocean, plan) = Current(OceanScoreMode.Combo);
        var move = ocean.Next(plan, Bite(Tug.Unknown, 3, 900, identical: A, statuses: [FishingIds.IdenticalCastStatus, FishingIds.PrizeCatchStatus]));
        Assert.Equal(new RodMove(RodMoveKind.Hook, FishingIds.TripleHook, A), move);
    }

    // ------------------------------------------------------------------ missions

    [Fact]
    public void A_mission_fish_is_multi_hooked_only_when_its_bite_can_be_told_apart()
    {
        var mission = new OceanScorePlan(OceanScoreMode.Mission, Krill, [new OceanScoreTarget(A, Tug.Weak, 200, 4, 7, 1, 1400, true)], Pool);
        foreach (var spectral in new[] { true, false })
        {
            var ocean = new OceanAngling(false, spectral, Tug.Weak, mission: true, score: mission, currentLeft: () => 100);
            var plan = ocean.Plan(new CatchRequest(Target, Krill, [], _ => null, AllLearned, 1100, []));
            Assert.Equal(new RodMove(RodMoveKind.Hook, FishingIds.TripleHook, A), ocean.Next(plan, Bite(Tug.Weak, 6, 900)));
            // Inside the fish data's 2-30 s but B's window too: no multi-hook.
            Assert.Equal(FishingIds.Hook, ocean.Next(plan, Bite(Tug.Weak, 4.75, 900)).Id);
            Assert.Equal(FishingIds.Hook, ocean.Next(plan, Bite(Tug.Weak, 25, 900)).Id);
            // An Identical Cast bite with another tug isn't the mission fish.
            Assert.Equal(FishingIds.Hook, ocean.Next(plan, Bite(Tug.Strong, 25, 900, identical: A)).Id);
        }
    }
}
