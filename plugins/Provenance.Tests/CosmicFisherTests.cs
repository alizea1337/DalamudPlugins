using System;
using System.Collections.Generic;
using System.Linq;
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
}
