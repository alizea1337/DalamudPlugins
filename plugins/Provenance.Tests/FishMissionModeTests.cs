using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using Xunit;
using static Provenance.Tests.FishCases;

namespace Provenance.Tests;

/// <summary>The angler's mission mode: a set of fish, variety, collectables, the missions' own hooksets, size, limited bait.</summary>
public class FishMissionModeTests
{
    private const uint MissionBait = 45947, OtherBait = 45948;

    // A stellar hole's fish: no bite times, tug and hookset known.
    private static readonly FishInfo Weak = Fish(45693, Tug.Weak, HookSet.Precise, bait: 0);
    private static readonly FishInfo Strong = Fish(45694, Tug.Strong, HookSet.Powerful, bait: 0);
    private static readonly FishInfo Legend = Fish(45695, Tug.Legendary, HookSet.Powerful, bait: 0, big: true);
    private static readonly FishInfo AlsoWeak = Fish(45696, Tug.Weak, HookSet.Precise, bait: 0);
    private static readonly FishInfo NoHookset = Fish(45697, Tug.Strong, HookSet.Unknown, bait: 0);
    // A mooch chain: tackle -> 45844 (!) -> 45845 (!!).
    private static readonly FishInfo Link = Fish(45844, Tug.Weak, HookSet.Precise, bait: MissionBait);
    private static readonly FishInfo Mooched = Fish(45845, Tug.Strong, HookSet.Powerful, bait: 0, mooch: new uint[] { 45844 });
    private static readonly FishInfo Lured = Fish(45698, Tug.Strong, HookSet.Powerful, bait: 0, lure: "Ambitious");

    private static readonly FishInfo[] Hole = { Weak, Strong, Legend, AlsoWeak, NoHookset, Link, Mooched, Lured };

    private static FishInfo? HoleData(uint id) => Hole.FirstOrDefault(f => f.ItemId == id);

    private static MissionCatch Mission(params FishInfo[] fish) => new()
    {
        Targets = fish.Select(f => new MissionTargetFish(f, MissionBait)).ToList(),
    };

    private static CatchPlan Plan(MissionCatch mission, IReadOnlySet<uint>? learned = null, bool buffs = false, int maxGp = 900)
        => MissionPlanner.Plan(new MissionRequest(mission, Array.Empty<FishInfo>(), HoleData, learned ?? AllLearned, maxGp, buffs, false));

    private static RodSnapshot ReadyM(uint bait = MissionBait) => Ready(bait) with { Left = 5 };

    private static RodSnapshot Bite(Tug tug, uint mooch = 0) => ReadyM() with
    {
        Phase = RodPhase.Bite, Tug = tug, SinceCast = 9, Cast = new RodCast(new CastContext(mooch, false)),
        Ready = id => id is not (FishingIds.StellarHookset or FishingIds.Multihook),
    };

    // ------------------------------------------------------------------ the plan

    [Fact]
    public void Every_fish_that_counts_gets_a_route_and_a_rule_on_the_tackle_cast()
    {
        var plan = Plan(Mission(Weak, Strong, Legend));
        Assert.Null(plan.Problem);
        Assert.NotNull(plan.Mission);
        Assert.Equal(new uint[] { 45693, 45694, 45695 }, plan.TargetRoutes.Select(r => r.Fish.ItemId));
        Assert.All(plan.TargetRoutes, r => Assert.Equal(MissionBait, r.Bait));
        Assert.Same(plan.TargetRoutes[0], plan.TargetRoute);
        Assert.Empty(plan.Predators);
        var tackle = plan.RulesFor(CastContext.Tackle(false));
        Assert.Equal(new uint[] { 45693, 45694, 45695 }, tackle.Select(r => r.FishId));
        Assert.All(tackle, r => Assert.Equal(CatchRole.Target, r.Role));
        Assert.All(tackle, r => Assert.Null(r.From));
        Assert.Equal(tackle, plan.RulesFor(CastContext.Tackle(true)));
    }

    [Fact]
    public void A_mooch_chain_hooks_its_link_for_the_fish_at_its_end()
    {
        var plan = Plan(Mission(Mooched));
        var route = Assert.Single(plan.TargetRoutes);
        Assert.Equal(new uint[] { 45844 }, route.Chain.Select(c => c.ItemId));
        var link = Assert.Single(plan.RulesFor(CastContext.Tackle(false)));
        Assert.Equal((45844u, CatchRole.Chain, 45845u), (link.FishId, link.Role, link.RouteFish));
        var end = Assert.Single(plan.RulesFor(new CastContext(45844, false)));
        Assert.Equal((45845u, CatchRole.Target, 0u), (end.FishId, end.Role, end.For));
    }

    [Fact]
    public void Fish_that_cannot_come_are_left_out_and_nothing_left_fails_the_plan()
    {
        var plan = Plan(Mission(Lured, Weak), learned: Without(FishingIds.AmbitiousLure));
        Assert.Null(plan.Problem);
        Assert.Equal(new uint[] { 45693 }, plan.TargetRoutes.Select(r => r.Fish.ItemId));
        Assert.Equal(CatchProblemKind.NoTargets, Plan(Mission(Lured), learned: Without(FishingIds.AmbitiousLure)).Problem?.Kind);
        Assert.Equal(CatchProblemKind.NoTargets, Plan(new MissionCatch()).Problem?.Kind);
        var noBait = new MissionCatch { Targets = new[] { new MissionTargetFish(Weak, 0) } };
        Assert.Equal(CatchProblemKind.NoBait, Plan(noBait).Problem?.Kind);
        Assert.Equal(CatchProblemKind.NoBait, Plan(new MissionCatch { AnyFish = true }).Problem?.Kind);
    }

    [Fact]
    public void Collectables_need_collect_learned()
    {
        var mission = Mission(Weak) with { KeepCollectables = true };
        Assert.Null(Plan(mission).Problem);
        var problem = Plan(mission, learned: Without(FishingIds.Collect)).Problem;
        Assert.Equal((CatchProblemKind.MissingAction, FishingIds.Collect), (problem?.Kind, problem?.Action));
    }

    // ------------------------------------------------------------------ bites

    [Theory]
    [InlineData(Tug.Weak, 45693u)]
    [InlineData(Tug.Strong, 45694u)]
    [InlineData(Tug.Legendary, 45695u)]
    public void A_bite_with_a_counting_fishs_tug_is_hooked_with_its_hookset(Tug tug, uint fish)
    {
        var plan = Plan(Mission(Weak, Strong, Legend));
        var move = CatchDecider.Next(plan, Bite(tug));
        Assert.Equal((RodMoveKind.Hook, FishingIds.Hook, fish), (move.Kind, move.Id, move.Fish));
        // Under Patience: the fish's own hookset.
        var fortune = CatchDecider.Next(plan, Bite(tug) with { Statuses = Statuses((FishingIds.AnglersFortune, 1)) });
        Assert.Equal(tug == Tug.Weak ? FishingIds.PrecisionHookset : FishingIds.PowerfulHookset, fortune.Id);
    }

    [Fact]
    public void A_bite_no_counting_fish_has_is_let_go_which_saves_the_bait()
    {
        var plan = Plan(Mission(Weak));
        Assert.Equal(RodMove.RestBite(), CatchDecider.Next(plan, Bite(Tug.Strong)));
        Assert.Equal(RodMove.RestBite(), CatchDecider.Next(plan, Bite(Tug.Weak) with { Left = 0 }));
    }

    [Fact]
    public void Any_fish_hooks_whatever_bites()
    {
        var plan = Plan(new MissionCatch { AnyFish = true, Bait = MissionBait });
        Assert.Null(plan.Problem);
        foreach (var tug in new[] { Tug.Weak, Tug.Strong, Tug.Legendary, Tug.Unknown })
            Assert.Equal(new RodMove(RodMoveKind.Hook, FishingIds.Hook, 0), CatchDecider.Next(plan, Bite(tug)));
        Assert.Equal(new RodMove(RodMoveKind.Cast, FishingIds.Cast, 0), CatchDecider.Next(plan, ReadyM()));
    }

    [Fact]
    public void Variety_lets_the_kinds_already_caught_go_and_hooks_the_others()
    {
        var plan = Plan(Mission(Weak, Strong, AlsoWeak) with { Variety = true });
        var caught = new HashSet<uint> { 45693 };
        bool Counts(uint f) => !caught.Contains(f);
        // "!" is still another kind's tug: hooked, for that one.
        var weak = CatchDecider.Next(plan, Bite(Tug.Weak) with { Counts = Counts });
        Assert.Equal((RodMoveKind.Hook, 45696u), (weak.Kind, weak.Fish));
        caught.Add(45696);
        Assert.Equal(RodMove.RestBite(), CatchDecider.Next(plan, Bite(Tug.Weak) with { Counts = Counts }));
        Assert.Equal(RodMoveKind.Hook, CatchDecider.Next(plan, Bite(Tug.Strong) with { Counts = Counts }).Kind);
        // Every kind caught but more wanted: nothing here counts any more.
        caught.Add(45694);
        Assert.Equal(CatchEnd.NoTargets, CatchDecider.Next(plan, ReadyM() with { Counts = Counts }).End);
    }

    [Fact]
    public void Stellar_hookset_hooks_counting_fish_whenever_ready()
    {
        var plan = Plan(Mission(Weak, Mooched) with { StellarHookset = true });
        var ready = Bite(Tug.Weak) with { Ready = _ => true };
        // A bite of 45844 is a chain link (hooked to be mooched): plain Hook.
        Assert.Equal(FishingIds.Hook, CatchDecider.Next(Plan(Mission(Mooched) with { StellarHookset = true }), ready).Id);
        Assert.Equal(new RodMove(RodMoveKind.Hook, FishingIds.StellarHookset, 45693), CatchDecider.Next(plan, ready));
        // Recasting: the fish's own hookset.
        Assert.Equal(FishingIds.Hook, CatchDecider.Next(plan, Bite(Tug.Weak)).Id);
        // A mooch's end counts too.
        var mooch = Bite(Tug.Strong, mooch: 45844) with { Ready = _ => true };
        Assert.Equal(new RodMove(RodMoveKind.Hook, FishingIds.StellarHookset, 45845), CatchDecider.Next(plan, mooch));
        // Without the mission lending it, never.
        Assert.Equal(FishingIds.Hook, CatchDecider.Next(Plan(Mission(Weak)), ready).Id);
    }

    [Fact]
    public void Multihook_hooks_counting_fish_from_tackle_while_it_has_charges_never_a_mooch()
    {
        var plan = Plan(Mission(Weak, Mooched) with { Multihook = true });
        var ready = Bite(Tug.Weak) with { Ready = _ => true };
        Assert.Equal(new RodMove(RodMoveKind.Hook, FishingIds.Multihook, 45693), CatchDecider.Next(plan, ready));
        var mooch = Bite(Tug.Strong, mooch: 45844) with { Ready = _ => true };
        Assert.Equal(FishingIds.Hook, CatchDecider.Next(plan, mooch).Id);
        // No charges left (the slot's action isn't ready).
        Assert.Equal(FishingIds.Hook, CatchDecider.Next(plan, Bite(Tug.Weak)).Id);
    }

    // ------------------------------------------------------------------ between casts

    [Fact]
    public void Collectables_turn_collect_on_before_the_cast()
    {
        var plan = Plan(Mission(Weak) with { KeepCollectables = true });
        Assert.Equal(RodMove.Use(FishingIds.Collect), CatchDecider.Next(plan, ReadyM()));
        var on = ReadyM() with { Statuses = Statuses((FishingIds.CollectStatus, 1)) };
        Assert.Equal(new RodMove(RodMoveKind.Cast, FishingIds.Cast, 45693), CatchDecider.Next(plan, on));
        // Other missions keep it off, as the order run does.
        Assert.Equal(RodMove.Use(FishingIds.Collect), CatchDecider.Next(Plan(Mission(Weak)), on));
        Assert.Equal(new RodMove(RodMoveKind.Cast, FishingIds.Cast, 45693), CatchDecider.Next(Plan(Mission(Weak)), ReadyM()));
    }

    [Fact]
    public void Limited_bait_ends_the_session_when_it_runs_out_and_two_baits_are_both_used()
    {
        var mission = new MissionCatch
        {
            Targets = new[] { new MissionTargetFish(Weak, MissionBait), new MissionTargetFish(Strong, OtherBait) },
            LimitedBait = true,
        };
        var plan = Plan(mission);
        // The bait on the line first; then whichever is left.
        Assert.Equal(new RodMove(RodMoveKind.Cast, FishingIds.Cast, 45694), CatchDecider.Next(plan, ReadyM(OtherBait)));
        var firstGone = ReadyM() with { BaitCount = id => id == OtherBait ? 3 : 0 };
        Assert.Equal(new RodMove(RodMoveKind.ChangeBait, OtherBait, 45694), CatchDecider.Next(plan, firstGone));
        var allGone = ReadyM() with { BaitCount = _ => 0 };
        Assert.Equal(CatchEnd.NoBait, CatchDecider.Next(plan, allGone).End);
    }

    [Fact]
    public void A_landed_chain_link_is_mooched_for_the_fish_at_its_end()
    {
        var plan = Plan(Mission(Mooched));
        var landed = ReadyM() with { LastCatch = 45844, JustCaught = true, CanMooch = true };
        Assert.Equal(new RodMove(RodMoveKind.Mooch, FishingIds.Mooch, 45845), CatchDecider.Next(plan, landed));
        // Once the fish at its end no longer counts, the link isn't worth mooching.
        Assert.Equal(CatchEnd.NoTargets, CatchDecider.Next(plan, landed with { Counts = _ => false }).End);
    }

    [Fact]
    public void Identical_cast_follows_a_counting_fish_straight_from_tackle()
    {
        var plan = Plan(Mission(Weak, Legend), buffs: true);
        Assert.True(plan.Buffs.IdenticalCastTarget);
        var landed = ReadyM() with { LastCatch = 45693, JustCaught = true, CanIdenticalCast = true, Statuses = Statuses((FishingIds.ChumStatus, 1)) };
        Assert.Equal(RodMove.Use(FishingIds.IdenticalCast, 45693), CatchDecider.Next(plan, landed));
        // Not for a kind that no longer counts (variety), nor for a big fish.
        Assert.NotEqual(FishingIds.IdenticalCast, CatchDecider.Next(plan, landed with { Counts = f => f != 45693 }).Id);
        Assert.NotEqual(FishingIds.IdenticalCast, CatchDecider.Next(plan, landed with { LastCatch = 45695 }).Id);
    }

    [Fact]
    public void Size_missions_put_patience_on_before_tackle_casts_when_every_hookset_is_known()
    {
        var plan = Plan(Mission(Weak, Strong) with { Large = true }, buffs: true);
        Assert.True(plan.Buffs.PatienceOnTackle);
        Assert.Equal(FishingIds.PatienceIIGp + FishingIds.HooksetGp, plan.Buffs.GpTarget);
        Assert.Equal(RodMove.Use(FishingIds.PatienceII), CatchDecider.Next(plan, ReadyM()));
        // Not enough GP for Patience II and the hookset: Patience.
        Assert.Equal(RodMove.Use(FishingIds.Patience), CatchDecider.Next(plan, ReadyM() with { Gp = 400 }));
        // Under it: cast (Chum only when its GP leaves Patience's).
        var under = ReadyM() with { Statuses = Statuses((FishingIds.AnglersFortune, 1), (FishingIds.ChumStatus, 1)) };
        Assert.Equal(new RodMove(RodMoveKind.Cast, FishingIds.Cast, 45693), CatchDecider.Next(plan, under));
        // A fish whose hookset isn't known would get away under Patience: none then.
        Assert.False(Plan(Mission(Weak, NoHookset) with { Large = true }, buffs: true).Buffs.PatienceOnTackle);
        Assert.False(Plan(Mission(Weak, Strong) with { Large = true }, buffs: false).Buffs.PatienceOnTackle);
        Assert.False(Plan(Mission(Weak, Strong), buffs: true).Buffs.PatienceOnTackle);
    }

    [Fact]
    public void The_line_out_waits_for_any_bite_while_the_mission_wants_more()
    {
        var plan = Plan(Mission(Weak, Strong));
        var line = ReadyM() with { Phase = RodPhase.LineOut, SinceCast = 50, Cast = new RodCast(CastContext.Tackle(false)) };
        Assert.Equal(RodMove.Idle(), CatchDecider.Next(plan, line));
        Assert.Equal(RodMove.RestNow(CatchEnd.Done), CatchDecider.Next(plan, line with { Left = 0 }));
        Assert.Equal(RodMove.RestNow(), CatchDecider.Next(plan, line with { Counts = _ => false }));
    }

    [Fact]
    public void Order_plans_ignore_what_counts_for_missions()
    {
        // The order run's snapshot never sets Counts; even set, it changes nothing there.
        var plan = FishCases.Plan(Straight);
        var bite = Biting(Tug.Weak, 7, CastContext.Tackle(false)) with { Counts = _ => false };
        Assert.Equal(RodMoveKind.Hook, CatchDecider.Next(plan, bite).Kind);
        Assert.Null(plan.Mission);
        Assert.Equal(new[] { plan.TargetRoute }, plan.TargetRoutes);
        Assert.Equal(0u, plan.RulesFor(CastContext.Tackle(false))[0].For);
    }
}
