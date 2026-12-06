using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The mission board as a run reads it: which tabs it opens, and which offered missions it judges or leaves out (each
/// one left out with its reason). From a bug report on Auxesia with "Master missions" ticked: the Tool Mastery tab was
/// never opened, and the other classes' provisional missions dropped out of the debug log without a word.
/// </summary>
public class CosmicBoardTests
{
    private const uint Carpenter = 8, Alchemist = 14, Miner = 16;

    private static CosmicMission Craft(uint id, uint classJob = Carpenter, MissionRank rank = MissionRank.A, MissionKind kinds = MissionKind.None, uint second = 0)
        => new(id, "Mission " + id, Planet.Auxesia, classJob, second, rank, kinds, 0, 700, 1500,
            new[] { new MissionStep(100 + id, 200 + id, 48233, 1, 1) }, 48233, 5, new[] { new MissionTarget(200 + id, 1) },
            StellarAction.None, 0, new MissionReward(22, 13, 57));

    /// <summary>A miner's Tool Mastery mission as Auxesia's data has it: three objectives on text 312, scores 2,250 then 7,500 then open.</summary>
    private static CosmicMission MinerMastery(uint id, int credits = 60)
    {
        MissionObjective Stage(int bronze) => new(312, GatherGoal.ToolMastery, 1, bronze, 4, new MissionMarker(-475, 135, 120),
            Array.Empty<MissionTarget>(), Array.Empty<uint>(), StellarAction.GreaterReach, 0) { BonusSeconds = 60 };
        var stages = new[] { Stage(2250), Stage(7500), Stage(0) };
        return new CosmicMission(id, "Auxesia Geological Research", Planet.Auxesia, Miner, 0, MissionRank.EXPlus, MissionKind.Master, 120, 0, 0,
            Array.Empty<MissionStep>(), 0, 0, Array.Empty<MissionTarget>(), StellarAction.GreaterReach, 0,
            new MissionReward(credits, 40, 0, 52092, 120), Marker: stages[0].Marker, Objectives: stages);
    }

    private static Func<uint, CosmicMission?> Catalog(params CosmicMission[] missions)
    {
        var byId = missions.ToDictionary(m => m.Id);
        return id => byId.GetValueOrDefault(id);
    }

    // ------------------------------------------------------------------ tabs

    [Fact]
    public void Master_missions_on_Auxesia_open_the_Tool_Mastery_tab()
    {
        Assert.Equal(new[] { BoardTab.Basic, BoardTab.Mastery }, CosmicBoard.TabsToRead(MissionKind.Master, Planet.Auxesia));
    }

    [Fact]
    public void The_provisional_tab_is_read_for_chained_weather_and_time_missions_only()
    {
        Assert.Equal(new[] { BoardTab.Basic }, CosmicBoard.TabsToRead(MissionKind.None, Planet.Auxesia));
        Assert.Equal(new[] { BoardTab.Basic, BoardTab.Provisional }, CosmicBoard.TabsToRead(MissionKind.Chained, Planet.Oizys));
        Assert.Equal(new[] { BoardTab.Basic, BoardTab.Provisional, BoardTab.Mastery },
            CosmicBoard.TabsToRead(MissionKind.Weather | MissionKind.Time | MissionKind.Master, Planet.Auxesia));
    }

    [Fact]
    public void Tool_Mastery_is_only_looked_for_on_Auxesia()
    {
        Assert.Equal(new[] { BoardTab.Basic }, CosmicBoard.TabsToRead(MissionKind.Master, Planet.Oizys));
        Assert.Equal(new[] { BoardTab.Basic }, CosmicBoard.TabsToRead(MissionKind.Master, null));
    }

    // ------------------------------------------------------------------ what is judged, what is left out

    [Fact]
    public void Every_offered_mission_is_either_judged_or_left_out_with_a_reason()
    {
        // The reported board for the carpenter, cut down: its own EX mission, another class's provisional one, its own
        // weather mission (that extra was off), its own Tool Mastery mission, and a row the data doesn't have.
        var ex = Craft(1390, rank: MissionRank.EX);
        var otherClass = Craft(1559, Alchemist, MissionRank.EX, MissionKind.Time);
        var weather = Craft(1393, rank: MissionRank.EXPlus, kinds: MissionKind.Weather);
        var mastery = Craft(1395, rank: MissionRank.EXPlus, kinds: MissionKind.Master);
        var offered = new uint[] { 1390, 1559, 1393, 1395, 9999 };

        var sort = CosmicBoard.Sort(offered, Catalog(ex, otherClass, weather, mastery), Carpenter,
            m => CosmicBoard.KindProblem(m, MissionKind.Master, noEx: false, new uint[] { Carpenter, Alchemist, Miner }));

        Assert.Equal(new uint[] { 1390 }, sort.Candidates.Select(m => m.Id));
        Assert.Equal(new uint[] { 9999 }, sort.Unknown);
        Assert.Equal(new uint[] { 1559, 1393, 1395 }, sort.Skipped.Select(s => s.Mission.Id));
        Assert.All(sort.Skipped, s => Assert.False(string.IsNullOrWhiteSpace(s.Reason)));
        Assert.Contains("another class", Reason(sort, 1559), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("weather", Reason(sort, 1393), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Tool Mastery", Reason(sort, 1395));
    }

    [Fact]
    public void A_miners_Tool_Mastery_mission_is_judged_when_master_missions_are_on()
    {
        var mastery = MinerMastery(1619);
        var sort = CosmicBoard.Sort(new uint[] { 1619 }, Catalog(mastery), Miner,
            m => CosmicBoard.KindProblem(m, MissionKind.Master, noEx: false, new uint[] { Miner }));
        Assert.Equal(new uint[] { 1619 }, sort.Candidates.Select(m => m.Id));
        Assert.Empty(sort.Skipped);
    }

    [Fact]
    public void A_Tool_Mastery_mission_with_master_missions_off_says_so()
    {
        var sort = CosmicBoard.Sort(new uint[] { 1619 }, Catalog(MinerMastery(1619)), Miner,
            m => CosmicBoard.KindProblem(m, MissionKind.None, noEx: false, new uint[] { Miner }));
        Assert.Empty(sort.Candidates);
        Assert.Contains("Tool Mastery", Reason(sort, 1619));
    }

    [Fact]
    public void The_miners_Tool_Mastery_mission_is_ranked_and_taken_when_nothing_pays_more()
    {
        var mastery = MinerMastery(1619);
        var sort = CosmicBoard.Sort(new uint[] { 1619 }, Catalog(mastery), Miner,
            m => CosmicBoard.KindProblem(m, MissionKind.Master, noEx: false, new uint[] { Miner }));
        var ranking = CosmicPicker.Rank(sort.Candidates, m => CosmicPicker.JudgeGatherer(m, null, null), _ => null);
        Assert.Equal(1619u, ranking.Best!.Mission.Id);
    }

    // ------------------------------------------------------------------ the kinds a run takes (Settings.Allows)

    [Fact]
    public void Kind_problems_match_what_the_extras_allow()
    {
        var classes = new uint[] { Carpenter, Miner };
        Assert.Null(CosmicBoard.KindProblem(Craft(1), MissionKind.None, false, classes));
        Assert.Null(CosmicBoard.KindProblem(Craft(2, kinds: MissionKind.Chained), MissionKind.Chained, false, classes));
        Assert.NotNull(CosmicBoard.KindProblem(Craft(3, kinds: MissionKind.Chained), MissionKind.None, false, classes));
        Assert.NotNull(CosmicBoard.KindProblem(Craft(4, kinds: MissionKind.Critical), MissionKind.Critical, false, classes));
        Assert.NotNull(CosmicBoard.KindProblem(Craft(5, rank: MissionRank.EX), MissionKind.None, true, classes));
        // Two-class missions need the extra and the partner class among the run's classes.
        Assert.Null(CosmicBoard.KindProblem(Craft(6, kinds: MissionKind.TwoClass, second: Miner), MissionKind.TwoClass, false, classes));
        Assert.NotNull(CosmicBoard.KindProblem(Craft(7, kinds: MissionKind.TwoClass, second: 17), MissionKind.TwoClass, false, classes));
        Assert.NotNull(CosmicBoard.KindProblem(Craft(8, kinds: MissionKind.TwoClass, second: Miner), MissionKind.None, false, classes));
    }

    [Fact]
    public void The_debug_line_names_every_left_out_mission_grouped_by_reason()
    {
        var a = Craft(1559, Alchemist);
        var b = Craft(1587, 15);
        var c = Craft(1395, kinds: MissionKind.Master);
        var text = CosmicBoard.Describe(new[] { new SkippedMission(a, "Another class's mission"), new SkippedMission(c, "Not done yet"),
            new SkippedMission(b, "Another class's mission") }, new uint[] { 9999 });
        Assert.Equal("1559,1587 Another class's mission; 1395 Not done yet; 9999 not in the game data read", text);
    }

    // ------------------------------------------------------------------ review fixes

    [Fact]
    public void A_master_mission_is_preferred_over_better_paying_ones_when_master_missions_are_ticked()
    {
        var ex = Craft(1390, Miner, MissionRank.EX);
        var mastery = MinerMastery(1619);
        var ranking = CosmicPicker.Rank(new[] { ex, mastery },
            m => m.Mastery ? CosmicPicker.JudgeGatherer(m, null, null) : new Judgement(Tier.Gold, Basis.Estimated, "x", 60), _ => null);
        Assert.Equal(1390u, ranking.Best!.Mission.Id); // more Cosmocredits an hour
        Assert.Equal(1619u, CosmicBoard.Preferred(ranking.Choices, preferMastery: true)!.Mission.Id);
        Assert.Equal(1390u, CosmicBoard.Preferred(ranking.Choices, preferMastery: false)!.Mission.Id);
    }

    [Fact]
    public void Tool_Mastery_waits_for_the_final_cosmic_tool()
    {
        Assert.NotNull(CosmicBoard.MasteryProblem(MinerMastery(1619), CosmicTools.FinalStage - 1));
        Assert.NotNull(CosmicBoard.MasteryProblem(MinerMastery(1619), null));
        Assert.Null(CosmicBoard.MasteryProblem(MinerMastery(1619), CosmicTools.FinalStage));
        Assert.Null(CosmicBoard.MasteryProblem(Craft(1390), null));
    }

    [Fact]
    public void A_Tool_Mastery_tab_that_misbehaved_is_not_opened_again()
    {
        Assert.Equal(new[] { BoardTab.Basic }, CosmicBoard.TabsToRead(MissionKind.Master, Planet.Auxesia, masteryTabWorks: false));
    }

    [Fact]
    public void A_tick_overrides_the_extras_but_not_red_alerts_or_a_missing_second_class()
    {
        var classes = new uint[] { Carpenter };
        Assert.Null(CosmicBoard.KindProblem(Craft(1, kinds: MissionKind.Weather), MissionKind.None, false, classes, extrasOverridden: true));
        Assert.Null(CosmicBoard.KindProblem(Craft(2, kinds: MissionKind.Chained), MissionKind.None, false, classes, extrasOverridden: true));
        Assert.NotNull(CosmicBoard.KindProblem(Craft(3, kinds: MissionKind.Critical), MissionKind.None, false, classes, extrasOverridden: true));
        Assert.NotNull(CosmicBoard.KindProblem(Craft(4, kinds: MissionKind.TwoClass, second: Miner), MissionKind.None, false, classes, extrasOverridden: true));
    }

    [Fact]
    public void A_master_mission_that_brings_nothing_the_goal_values_is_ranked_like_the_rest()
    {
        var ex = new MissionChoice(Craft(1390, Miner, MissionRank.EX), new Judgement(Tier.Gold, Basis.Estimated, "x", 60), 110, 6600, 5, 300);
        var mastery = new MissionChoice(MinerMastery(1619), new Judgement(Tier.Bronze, Basis.Estimated, "x", 160), 60, 1350, 0, 0);
        Assert.Equal(1390u, CosmicBoard.Preferred(new[] { ex, mastery }, preferMastery: true)!.Mission.Id);
    }

    [Fact]
    public void An_unread_tool_stage_says_so_rather_than_that_the_tool_isnt_finished()
    {
        var unknown = CosmicBoard.MasteryProblem(MinerMastery(1619), null)!;
        var early = CosmicBoard.MasteryProblem(MinerMastery(1619), CosmicTools.FinalStage - 1)!;
        Assert.Contains("isn't known yet", unknown);
        Assert.NotEqual(unknown, early);
    }

    private static string Reason(BoardSort sort, uint id) => sort.Skipped.Single(s => s.Mission.Id == id).Reason;
}
