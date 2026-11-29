using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>Fishers' own stellar missions in the catalog: their kinds, what the loop takes, their fishing holes.</summary>
public class CosmicFisherTests
{
    /// <summary>The WKSMissionText row of each fisher kind (the first one where a kind has two).</summary>
    internal static uint TextOf(GatherGoal goal) => goal switch
    {
        GatherGoal.FishVariety => 113, GatherGoal.FishSpecified => 114, GatherGoal.FishAny => 115, GatherGoal.FishVarietyLimitedBait => 116,
        GatherGoal.FishLargestLimitedBait => 117, GatherGoal.FishCollectablesLimitedBait => 118, GatherGoal.FishSize => 119,
        GatherGoal.FishLargest => 120, GatherGoal.FishNumberAndSize => 121, GatherGoal.FishCollectables => 122, GatherGoal.FishToolMastery => 315,
        GatherGoal.Critical => 141, GatherGoal.TwoClass => 123, _ => 0,
    };

    /// <summary>A fisher's mission of a kind, with what its objective names and the fish at its hole.</summary>
    internal static CosmicMission Fisher(uint id, GatherGoal goal, int bronze = 0, int silver = 3000, int gold = 4000, uint classJob = 18, uint second = 0,
        MissionTarget[]? required = null, uint[]? scored = null, uint[]? area = null, MissionBait[]? baits = null, StellarAction action = StellarAction.None,
        int charges = 0, int variety = 0, int count = 0, int timeLimit = 1800, uint spot = 10043, MissionKind kinds = MissionKind.None)
    {
        var objective = new MissionObjective(TextOf(goal), goal, 1, bronze, 23, new MissionMarker(104, -269, 120), required ?? Array.Empty<MissionTarget>(),
            scored ?? Array.Empty<uint>(), action, charges)
        {
            FishVariety = variety,
            FishCount = count,
            FishingSpot = area is { Length: > 0 } ? spot : 0,
            AreaFish = area ?? Array.Empty<uint>(),
        };
        var b = baits ?? new[] { new MissionBait(45947, MissionBait.UnlimitedCount) };
        return new CosmicMission(id, "Mission " + id, Planet.SinusArdorum, classJob, second, MissionRank.B, kinds, timeLimit, silver, gold,
            Array.Empty<MissionStep>(), 0, 0, objective.Targets, action, charges, new MissionReward(30, 10, 0),
            Marker: objective.Marker, Bait: b.Length > 0 ? b[^1].ItemId : 0, Objectives: new[] { objective })
        {
            Baits = b,
        };
    }

    // ------------------------------------------------------------------ kinds

    /// <summary>What every text row classified as before the fisher's kinds came in (crafting and unknown rows: None).</summary>
    private static GatherGoal Before(uint text) => text switch
    {
        103 => GatherGoal.LimitedPoints,
        104 => GatherGoal.TimeAttack,
        105 => GatherGoal.Items,
        106 => GatherGoal.Chains,
        107 => GatherGoal.Boons,
        108 => GatherGoal.ChainsAndBoons,
        109 => GatherGoal.Collectables,
        110 or 112 => GatherGoal.Reduction,
        111 => GatherGoal.CollectablesAndItems,
        >= 123 and <= 138 => GatherGoal.TwoClass,
        139 or 141 or 144 => GatherGoal.Critical,
        >= 312 and <= 314 => GatherGoal.ToolMastery,
        _ => GatherGoal.None,
    };

    [Fact]
    public void Every_text_row_outside_the_fishers_own_classifies_as_before()
    {
        for (uint text = 0; text <= 1000; text++)
        {
            if (text is >= 113 and <= 122 or >= 315 and <= 317) continue;
            var goal = GatherGoals.FromText(text);
            Assert.Equal(Before(text), goal);
            Assert.False(goal.IsFishing());
            Assert.False(goal.FisherSupported());
        }
    }

    [Theory]
    [InlineData(113u, GatherGoal.FishVariety, true)]
    [InlineData(114u, GatherGoal.FishSpecified, true)]
    [InlineData(115u, GatherGoal.FishAny, true)]
    [InlineData(116u, GatherGoal.FishVarietyLimitedBait, true)]
    [InlineData(117u, GatherGoal.FishLargestLimitedBait, true)]
    [InlineData(118u, GatherGoal.FishCollectablesLimitedBait, true)]
    [InlineData(119u, GatherGoal.FishSize, true)]
    [InlineData(120u, GatherGoal.FishLargest, true)]
    [InlineData(121u, GatherGoal.FishNumberAndSize, true)]
    [InlineData(122u, GatherGoal.FishCollectables, true)]
    [InlineData(315u, GatherGoal.FishToolMastery, false)]
    [InlineData(316u, GatherGoal.FishToolMastery, false)]
    [InlineData(317u, GatherGoal.FishToolMastery, false)]
    public void The_fishers_text_rows_say_what_is_scored(uint text, GatherGoal goal, bool supported)
    {
        Assert.Equal(goal, GatherGoals.FromText(text));
        Assert.True(goal.IsFishing());
        Assert.Equal(supported, goal.FisherSupported());
        Assert.False(goal.Supported());
        Assert.False(goal.Estimable());
        Assert.Equal(supported, goal.SkipReason() == null);
    }

    [Fact]
    public void Fisher_kinds_are_grouped_by_what_they_score()
    {
        var fisher = Enum.GetValues<GatherGoal>().Where(g => g.FisherSupported()).ToList();
        Assert.Equal(10, fisher.Count);
        Assert.Equal(new[] { GatherGoal.FishVariety, GatherGoal.FishSpecified, GatherGoal.FishAny }, fisher.Where(g => g.ScoresTime()));
        Assert.True(GatherGoal.TimeAttack.ScoresTime());
        Assert.Equal(new[] { GatherGoal.FishVarietyLimitedBait, GatherGoal.FishLargestLimitedBait, GatherGoal.FishCollectablesLimitedBait }, fisher.Where(g => g.LimitedBait()));
        Assert.Equal(new[] { GatherGoal.FishLargestLimitedBait, GatherGoal.FishLargest, GatherGoal.FishSize, GatherGoal.FishNumberAndSize }, fisher.Where(g => g.ScoresSize()));
        Assert.Equal(new[] { GatherGoal.FishCollectablesLimitedBait, GatherGoal.FishCollectables }, fisher.Where(g => g.FishCollectables()));
        Assert.Equal(new[] { GatherGoal.FishVariety, GatherGoal.FishVarietyLimitedBait }, fisher.Where(g => g.CountsVariety()));
        // The gatherers' kinds have none of this.
        foreach (var g in Enum.GetValues<GatherGoal>().Where(g => !g.IsFishing() && g != GatherGoal.TimeAttack))
            Assert.False(g.ScoresTime() || g.LimitedBait() || g.ScoresSize() || g.FishCollectables() || g.CountsVariety());
    }

    [Fact]
    public void Left_out_fisher_missions_say_why_in_the_gatherers_words()
    {
        Assert.Equal("Tool Mastery missions for fishers come in a later version", GatherGoal.FishToolMastery.SkipReason());
        Assert.Equal("Tool Mastery missions for gatherers come in a later version", GatherGoal.ToolMastery.SkipReason());
        Assert.Equal("Red alert missions are left out: they end in gold or nothing", GatherGoal.Critical.SkipReason());
        Assert.Equal("Reduction missions come in a later version", GatherGoal.Reduction.SkipReason());
        Assert.Equal("Not a gathering mission", GatherGoal.None.SkipReason());
        Assert.Null(GatherGoal.Chains.SkipReason());
    }

    [Fact]
    public void A_fisher_mission_is_the_fishers_own_supported_kind_only()
    {
        Assert.True(Fisher(1, GatherGoal.FishVariety).IsFisherMission);
        Assert.True(Fisher(1, GatherGoal.FishNumberAndSize).IsOwnMission);
        Assert.False(Fisher(1, GatherGoal.FishVariety).IsGatherMission);
        Assert.False(Fisher(2, GatherGoal.FishToolMastery).IsFisherMission);
        Assert.False(Fisher(3, GatherGoal.Critical).IsFisherMission);
        Assert.False(Fisher(4, GatherGoal.TwoClass, second: 9).IsFisherMission);
        Assert.False(Fisher(5, GatherGoal.FishVariety, second: 9).IsFisherMission);
        Assert.False(Fisher(6, GatherGoal.FishVariety, classJob: 16).IsFisherMission);
        // Miners' and botanists' missions as before.
        Assert.True(CosmicGatherTests.Gatherer(7, GatherGoal.Chains).IsGatherMission);
        Assert.True(CosmicGatherTests.Gatherer(7, GatherGoal.Chains).IsOwnMission);
        Assert.False(CosmicGatherTests.Gatherer(8, GatherGoal.Chains, classJob: 18).IsGatherMission);
        Assert.False(CosmicGatherTests.Gatherer(8, GatherGoal.Chains, classJob: 18).IsFisherMission);
        var craft = CosmicPickerTestsAccess.Craft(9);
        Assert.False(craft.IsFisherMission || craft.IsGatherMission || craft.IsOwnMission);
    }

    [Fact]
    public void A_fisher_mission_carries_its_counts_hole_and_bait()
    {
        var m = Fisher(1, GatherGoal.FishVarietyLimitedBait, variety: 4, area: new uint[] { 45693, 45694, 45695 },
            baits: new[] { new MissionBait(45947, 6), new MissionBait(45948, 6) });
        Assert.Equal(4, m.FishVariety);
        Assert.Equal(0, m.FishCount);
        Assert.Equal(10043u, m.FishingSpot);
        Assert.Equal(new uint[] { 45693, 45694, 45695 }, m.AreaFish);
        Assert.Equal(12, m.BaitBudget);
        Assert.False(m.Baits[0].Unlimited);
        var unlimited = Fisher(2, GatherGoal.FishAny, count: 18);
        Assert.Equal(18, unlimited.FishCount);
        Assert.Equal(0, unlimited.BaitBudget);
        Assert.True(unlimited.Baits[0].Unlimited);
        Assert.Equal(0, Fisher(3, GatherGoal.FishAny, baits: Array.Empty<MissionBait>()).BaitBudget);
    }

    // ------------------------------------------------------------------ fishing holes

    /// <summary>
    /// A small copy of the game data's shape: each planet's block of FishingSpot rows starts with rows naming its areas
    /// (no fish), a few rows are empty, and every objective has a hole of its own whose row is its index plus an offset.
    /// </summary>
    private static readonly CosmicSpot[] Holes =
    {
        // Sinus Ardorum: header rows 10031-10039 (no fish, not listed), then holes from 10043 on (index + 10039).
        new(10043, 5206, new uint[] { 1, 2, 3 }), new(10044, 5207, new uint[] { 4, 5, 6 }), new(10045, 5208, new uint[] { 7, 8 }),
        new(10046, 5209, new uint[] { 9, 10 }), new(10047, 5206, new uint[] { 11, 12 }),
        // Phaenna: 11 header rows, so index + 10050.
        new(10108, 5286, new uint[] { 20, 21 }), new(10109, 5287, new uint[] { 22, 23 }), new(10110, 5288, new uint[] { 24, 25 }),
        // An empty row at 10111 (not listed), so index + 10051 after it.
        new(10112, 5289, new uint[] { 26, 27 }), new(10113, 5290, new uint[] { 28, 29 }),
    };

    [Fact]
    public void Objectives_naming_their_fish_find_the_one_hole_holding_them()
    {
        var found = MissionSpots.Resolve(new[]
        {
            new SpotObjective(10, 6, 5208, new uint[] { 8 }),
            new SpotObjective(11, 7, 5209, new uint[] { 9, 10 }),
            new SpotObjective(12, 59, 5287, new uint[] { 23 }),
            new SpotObjective(13, 62, 5290, new uint[] { 28 }),
            // Names fish of another area's hole: not placed by them.
            new SpotObjective(14, 99, 5206, new uint[] { 26 }),
        }, Holes);
        Assert.Equal(10045u, found[10]);
        Assert.Equal(10046u, found[11]);
        Assert.Equal(10109u, found[12]);
        Assert.Equal(10113u, found[13]);
        Assert.False(found.ContainsKey(14));
    }

    [Fact]
    public void Objectives_naming_no_fish_take_the_nearest_offset_that_lands_on_a_hole_of_their_area()
    {
        var found = MissionSpots.Resolve(new[]
        {
            new SpotObjective(1, 4, 5206, Array.Empty<uint>()),          // below the first anchor: the offset above (10039)
            new SpotObjective(2, 6, 5208, new uint[] { 7 }),             // anchor: 10045 - 6 = 10039
            new SpotObjective(3, 8, 5206, Array.Empty<uint>()),          // 8 + 10039 = 10047, a Weeping Pool hole
            new SpotObjective(4, 58, 5286, Array.Empty<uint>()),         // 58 + 10039 = 10097 is a header: the offset above (10050)
            new SpotObjective(5, 60, 5288, new uint[] { 25 }),           // anchor: 10110 - 60 = 10050
            new SpotObjective(6, 61, 5289, Array.Empty<uint>()),         // 61 + 10050 = 10111 is empty: the offset above (10051)
            new SpotObjective(7, 62, 5290, new uint[] { 29 }),           // anchor: 10113 - 62 = 10051
            new SpotObjective(8, 70, 5206, Array.Empty<uint>()),         // lands on no hole of its area: left out
            new SpotObjective(9, 0, 5206, Array.Empty<uint>()),          // not a fisher objective
        }, Holes);
        Assert.Equal(10043u, found[1]);
        Assert.Equal(10047u, found[3]);
        Assert.Equal(10108u, found[4]);
        Assert.Equal(10112u, found[6]);
        Assert.False(found.ContainsKey(8));
        Assert.False(found.ContainsKey(9));
    }

    [Fact]
    public void Objectives_sharing_an_index_share_the_hole()
    {
        var found = MissionSpots.Resolve(new[]
        {
            new SpotObjective(1, 5, 5207, new uint[] { 4 }),
            new SpotObjective(2, 5, 5207, Array.Empty<uint>()),
            new SpotObjective(3, 5, 5207, Array.Empty<uint>()),
        }, Holes);
        Assert.All(new uint[] { 1, 2, 3 }, todo => Assert.Equal(10044u, found[todo]));
    }

    [Fact]
    public void A_hole_two_indices_would_both_name_goes_to_neither()
    {
        var found = MissionSpots.Resolve(new[]
        {
            new SpotObjective(1, 6, 5208, new uint[] { 8 }),
            new SpotObjective(2, 9, 5208, new uint[] { 7 }),
            new SpotObjective(3, 7, 5209, new uint[] { 9 }),
        }, Holes);
        Assert.False(found.ContainsKey(1));
        Assert.False(found.ContainsKey(2));
        Assert.Equal(10046u, found[3]);
    }

    [Fact]
    public void An_offset_landing_on_another_index_hole_is_passed_over()
    {
        var found = MissionSpots.Resolve(new[]
        {
            new SpotObjective(1, 2, 5206, new uint[] { 1 }),        // anchor: 10043 - 2 = 10041
            new SpotObjective(2, 6, 5208, new uint[] { 8 }),        // anchor: 10045 - 6 = 10039
            // Below: 4 + 10041 = 10045, another area. Above: 4 + 10039 = 10043, its area, but index 2's hole: left out.
            new SpotObjective(3, 4, 5206, Array.Empty<uint>()),
            // 8 + 10039 = 10047, its area and nobody's: placed.
            new SpotObjective(4, 8, 5206, Array.Empty<uint>()),
        }, Holes);
        Assert.Equal(10043u, found[1]);
        Assert.False(found.ContainsKey(3));
        Assert.Equal(10047u, found[4]);
    }

    // ------------------------------------------------------------------ what counts, what's known

    private const uint Bait1 = 45947, Bait2 = 45948;
    private static readonly FishInfo A = FishCases.Fish(45693, Tug.Weak, HookSet.Precise, bait: Bait1);
    private static readonly FishInfo B = FishCases.Fish(45694, Tug.Strong, HookSet.Powerful, bait: Bait2);
    private static readonly FishInfo C = FishCases.Fish(45695, Tug.Legendary, HookSet.Powerful, bait: 0);
    private static readonly FishInfo Chained = FishCases.Fish(45696, Tug.Strong, HookSet.Powerful, bait: 0, mooch: new uint[] { 45694 });
    private static readonly uint[] Hole3 = { 45693, 45694, 45695 };

    private static FishInfo? Data(uint id) => new[] { A, B, C, Chained }.FirstOrDefault(f => f.ItemId == id);

    [Theory]
    [InlineData(GatherGoal.FishVariety)]
    [InlineData(GatherGoal.FishVarietyLimitedBait)]
    [InlineData(GatherGoal.FishLargest)]
    [InlineData(GatherGoal.FishSize)]
    public void Kinds_naming_no_fish_count_every_fish_at_the_hole(GatherGoal goal)
    {
        var m = Fisher(1, goal, area: Hole3, variety: 3);
        Assert.Equal(Hole3, FisherMissions.CountingFish(m));
        var plan = FisherMissions.Plan(m, Data);
        Assert.Null(plan.SkipReason);
        Assert.False(plan.Catch.AnyFish);
        Assert.Equal(Hole3, plan.Catch.TargetIds);
        Assert.Equal(goal.CountsVariety(), plan.Catch.Variety);
        Assert.Equal(goal.ScoresSize(), plan.Catch.Large);
    }

    [Fact]
    public void So_many_fish_hooks_whatever_bites_on_the_missions_bait()
    {
        var plan = FisherMissions.Plan(Fisher(1, GatherGoal.FishAny, area: Hole3, count: 18), Data);
        Assert.Null(plan.SkipReason);
        Assert.True(plan.Catch.AnyFish);
        Assert.Equal(Bait1, plan.Catch.Bait);
        Assert.Empty(plan.Catch.Targets);
    }

    [Fact]
    public void Named_fish_are_what_counts_specified_scored_or_collectable()
    {
        var specified = Fisher(1, GatherGoal.FishSpecified, required: new[] { new MissionTarget(45694, 2) }, area: Hole3);
        Assert.Equal(new uint[] { 45694 }, FisherMissions.CountingFish(specified));
        var collectables = FisherMissions.Plan(Fisher(2, GatherGoal.FishCollectables, scored: new uint[] { 45693, 45695 }, area: Hole3,
            action: StellarAction.StellarHookset), Data);
        Assert.Equal(new uint[] { 45693, 45695 }, collectables.Counting);
        Assert.True(collectables.Catch.KeepCollectables);
        Assert.True(collectables.Catch.StellarHookset);
        Assert.False(collectables.Catch.Large);
        // A size kind with a scored list counts that list, not the hole.
        Assert.Equal(new uint[] { 45695 }, FisherMissions.CountingFish(Fisher(3, GatherGoal.FishLargestLimitedBait, scored: new uint[] { 45695 }, area: Hole3)));
        var multihook = FisherMissions.Plan(Fisher(4, GatherGoal.FishSpecified, required: new[] { new MissionTarget(45693, 3) }, action: StellarAction.Multihook, charges: 2), Data);
        Assert.True(multihook.Catch.Multihook);
        Assert.False(multihook.Catch.StellarHookset);
    }

    [Fact]
    public void Missions_whose_fish_we_dont_know_are_skipped_with_a_reason()
    {
        Assert.Equal("The fish it asks for aren't in Provenance's fish data",
            FisherMissions.Plan(Fisher(1, GatherGoal.FishSpecified, required: new[] { new MissionTarget(45693, 1), new MissionTarget(99999, 1) }), Data).SkipReason);
        Assert.Equal("The fish it scores aren't in Provenance's fish data",
            FisherMissions.Plan(Fisher(2, GatherGoal.FishNumberAndSize, scored: new uint[] { 99998, 99999 }, area: Hole3), Data).SkipReason);
        // Some of a scored list known: those are fished.
        var partly = FisherMissions.Plan(Fisher(3, GatherGoal.FishNumberAndSize, scored: new uint[] { 45693, 99999 }), Data);
        Assert.Null(partly.SkipReason);
        Assert.Equal(new uint[] { 99999 }, partly.Unknown);
        Assert.Equal("No bait is known for its fish",
            FisherMissions.Plan(Fisher(4, GatherGoal.FishSize, scored: new uint[] { 45695 }, baits: Array.Empty<MissionBait>()), Data).SkipReason);
        Assert.Equal("Tool Mastery missions for fishers come in a later version", FisherMissions.Plan(Fisher(5, GatherGoal.FishToolMastery, area: Hole3), Data).SkipReason);
        Assert.Equal("Red alert missions are left out: they end in gold or nothing", FisherMissions.Plan(Fisher(6, GatherGoal.Critical, area: Hole3), Data).SkipReason);
        Assert.Equal("Not a fisher mission", FisherMissions.Plan(Fisher(7, GatherGoal.FishVariety, second: 9, area: Hole3), Data).SkipReason);
    }

    [Fact]
    public void A_hole_known_too_little_for_a_variety_mission_hooks_whatever_bites()
    {
        var m = Fisher(1, GatherGoal.FishVariety, area: new uint[] { 45693, 99998, 99999 }, variety: 2);
        var plan = FisherMissions.Plan(m, Data);
        Assert.Null(plan.SkipReason);
        Assert.True(plan.Catch.AnyFish);
        // Known well enough: the known ones (still preferring kinds not caught).
        Assert.False(FisherMissions.Plan(m with { Objectives = new[] { m.Objective! with { FishVariety = 1 } } }, Data).Catch.AnyFish);
        // A hole whose fish aren't known at all: any fish.
        Assert.True(FisherMissions.Plan(Fisher(2, GatherGoal.FishLargest), Data).Catch.AnyFish);
    }

    [Fact]
    public void Bait_is_the_missions_own_matching_the_fish_when_it_hands_out_two()
    {
        var two = Fisher(1, GatherGoal.FishVariety, area: Hole3, baits: new[] { new MissionBait(Bait1, 999), new MissionBait(Bait2, 999) });
        Assert.Equal(Bait1, FisherMissions.BaitFor(two, A, Data));
        Assert.Equal(Bait2, FisherMissions.BaitFor(two, B, Data));
        // Unknown bait in our data: the mission's first.
        Assert.Equal(Bait1, FisherMissions.BaitFor(two, C, Data));
        // A mooched fish: the bait of its chain's first fish.
        Assert.Equal(Bait2, FisherMissions.BaitFor(two, Chained, Data));
        // The mission hands out none: the fish's own.
        Assert.Equal(Bait2, FisherMissions.BaitFor(Fisher(2, GatherGoal.FishSize, baits: Array.Empty<MissionBait>()), B, Data));
        var limited = FisherMissions.Plan(Fisher(3, GatherGoal.FishVarietyLimitedBait, area: Hole3, variety: 3, baits: new[] { new MissionBait(Bait1, 20) }), Data);
        Assert.True(limited.Catch.LimitedBait);
        Assert.All(limited.Catch.Targets, t => Assert.Equal(Bait1, t.Bait));
    }

    // ------------------------------------------------------------------ the tally

    [Fact]
    public void A_variety_tally_counts_each_kind_once()
    {
        var tally = new FisherTally(Fisher(1, GatherGoal.FishVariety, area: Hole3, variety: 2));
        Assert.Equal(2, tally.Left);
        Assert.True(tally.Add(45693, 1));
        Assert.False(tally.Counts(45693));
        Assert.False(tally.Add(45693, 2));
        Assert.False(tally.Add(12345, 1));
        Assert.Equal(1, tally.Left);
        Assert.True(tally.Add(45695, 1));
        Assert.Equal(0, tally.Left);
        Assert.Equal("2 of 2 kinds", tally.Describe());
    }

    [Fact]
    public void A_specified_tally_counts_each_fish_up_to_what_is_asked()
    {
        var tally = new FisherTally(Fisher(1, GatherGoal.FishSpecified, required: new[] { new MissionTarget(45693, 2), new MissionTarget(45694, 1) }, area: Hole3));
        Assert.Equal(3, tally.Left);
        Assert.False(tally.Add(45695, 1));
        tally.Add(45693, 2);
        Assert.False(tally.Counts(45693));
        Assert.True(tally.Counts(45694));
        Assert.Equal(1, tally.Left);
        Assert.Equal("2 of 3 asked for", tally.Describe());
    }

    [Fact]
    public void A_so_many_fish_tally_counts_every_catch_and_collectables_only_collectables()
    {
        var any = new FisherTally(Fisher(1, GatherGoal.FishAny, area: Hole3, count: 5));
        any.Add(45693, 2);
        any.Add(45694, 1);
        Assert.Equal(2, any.Left);
        Assert.Equal("3 of 5 fish", any.Describe());
        var unknownHole = new FisherTally(Fisher(2, GatherGoal.FishAny, count: 2));
        Assert.True(unknownHole.Add(77777, 1));
        var collectables = new FisherTally(Fisher(3, GatherGoal.FishCollectables, scored: new uint[] { 45693 }, area: Hole3));
        Assert.False(collectables.Add(45693, 1));
        Assert.True(collectables.Add(45693, 1, collectable: true));
        Assert.Equal(int.MaxValue, collectables.Left);
        Assert.Equal("1 caught", collectables.Describe());
    }

    // ------------------------------------------------------------------ learning: the gatherers' rules

    [Theory]
    [InlineData(GatherGoal.FishVariety)]
    [InlineData(GatherGoal.FishLargestLimitedBait)]
    [InlineData(GatherGoal.FishCollectables)]
    [InlineData(GatherGoal.FishNumberAndSize)]
    public void Fisher_missions_are_tried_once_then_go_by_their_runs(GatherGoal goal)
    {
        var m = Fisher(1, goal, area: Hole3, bronze: 1000, silver: 3000, gold: 4000);
        var untried = CosmicPicker.JudgeGatherer(m, null, null);
        Assert.Equal((Tier.Gold, Basis.Estimated), (untried.Tier, untried.Basis));
        Assert.Equal("not tried yet: one run will tell", untried.Reason);

        var r = new MissionRecord();
        r.AddGatherRun(Tier.Silver, 3200, 1500);
        Assert.Equal("missed gold once; trying again", CosmicPicker.JudgeGatherer(m, r, null).Reason);
        r.AddGatherRun(Tier.Bronze, 1500, 1600);
        var dropped = CosmicPicker.JudgeGatherer(m, r, null);
        Assert.Equal((Tier.Silver, Basis.Learned), (dropped.Tier, dropped.Basis));

        var golded = new MissionRecord();
        golded.AddGatherRun(Tier.Gold, 4100, 1200);
        Assert.Equal((Tier.Gold, Basis.Learned), (CosmicPicker.JudgeGatherer(m, golded, null).Tier, CosmicPicker.JudgeGatherer(m, golded, null).Basis));
        Assert.Equal(1200, CosmicPicker.JudgeGatherer(m, golded, null).Seconds, 6);
    }

    [Fact]
    public void A_fisher_mission_that_never_reached_bronze_is_tried_again_an_hour_on()
    {
        var m = Fisher(1, GatherGoal.FishSize, area: Hole3, bronze: 2000);
        var r = new MissionRecord();
        var last = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        r.AddGatherRun(Tier.None, 500, 1800, last.AddMinutes(-40));
        r.AddGatherRun(Tier.None, 800, 1800, last);
        var soon = CosmicPicker.JudgeGatherer(m, r, null, now: last.AddMinutes(30));
        Assert.Equal(Tier.None, soon.Tier);
        Assert.StartsWith("Didn't reach bronze", soon.Reason);
        var later = CosmicPicker.JudgeGatherer(m, r, null, now: last.AddMinutes(61));
        Assert.Equal(Tier.Gold, later.Tier);
        Assert.Equal("didn't reach bronze in earlier runs; trying again an hour on", later.Reason);
    }

    [Fact]
    public void Fisher_kinds_the_loop_leaves_out_are_skipped_by_the_judge_too()
    {
        var tm = CosmicPicker.JudgeGatherer(Fisher(1, GatherGoal.FishToolMastery), null, null);
        Assert.Equal((Tier.None, "Tool Mastery missions for fishers come in a later version"), (tm.Tier, tm.Reason));
        Assert.Equal(Tier.None, CosmicPicker.JudgeGatherer(Fisher(2, GatherGoal.Critical), null, null).Tier);
    }

    [Theory]
    [InlineData(GatherGoal.FishVariety, 16800, 120)]
    [InlineData(GatherGoal.FishSpecified, 15300, 270)]
    [InlineData(GatherGoal.FishAny, 17950, 30)]
    [InlineData(GatherGoal.FishSize, 37000, 1800)]
    public void A_fisher_time_attack_is_reckoned_as_long_as_gold_allows(GatherGoal goal, int gold, double used)
    {
        var m = Fisher(1, goal, gold: gold, timeLimit: 1800);
        Assert.Equal(used + CosmicPicker.GatherOverheadSeconds, CosmicPicker.GatherSeconds(m, null), 6);
    }
}
