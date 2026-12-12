using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Crafting;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The "Selected missions" goal: missions not yet done on gold start ticked, the player ticks and unticks any, a gold
/// result unticks it; on the board a ticked mission that reaches gold goes first, else the best other one meanwhile.
/// </summary>
public class CosmicSelectionTests
{
    private static CosmicMission Craft(uint id, uint classJob = 8, MissionRank rank = MissionRank.A, MissionKind kinds = MissionKind.None, int credits = 20)
        => new(id, "Mission " + id, Planet.Auxesia, classJob, 0, rank, kinds, 0, 700, 1500,
            new[] { new MissionStep(100 + id, 200 + id, 48233, 1, 1) }, 48233, 5, new[] { new MissionTarget(200 + id, 1) },
            StellarAction.None, 0, new MissionReward(credits, 10, 0));

    // ------------------------------------------------------------------ ticks

    [Fact]
    public void Missions_not_yet_on_gold_start_ticked_and_gold_ones_unticked()
    {
        var s = new MissionSelection();
        Assert.True(s.IsSelected(1, golded: false));
        Assert.False(s.IsSelected(2, golded: true));
    }

    [Fact]
    public void The_player_can_untick_and_tick_any_mission()
    {
        var s = new MissionSelection();
        s.Set(1, golded: false, on: false);
        s.Set(2, golded: true, on: true);
        Assert.False(s.IsSelected(1, golded: false));
        Assert.True(s.IsSelected(2, golded: true));
        s.Set(1, golded: false, on: true);
        Assert.True(s.IsSelected(1, golded: false));
    }

    [Fact]
    public void A_gold_result_unticks_the_mission()
    {
        var s = new MissionSelection();
        s.Set(2, golded: true, on: true); // ticked again by hand, to do it once more
        s.GoldReached(2);
        Assert.False(s.IsSelected(2, golded: true));
        // One that wasn't gold before is gold now, so it's unticked as well.
        s.GoldReached(1);
        Assert.False(s.IsSelected(1, golded: true));
    }

    [Fact]
    public void The_selector_lists_missions_with_a_gold_to_reach_that_the_loop_can_do()
    {
        Assert.True(MissionSelection.Listable(Craft(1)));
        Assert.True(MissionSelection.Listable(Craft(2, kinds: MissionKind.Weather)));
        Assert.False(MissionSelection.Listable(Craft(3, kinds: MissionKind.Critical)));
        Assert.False(MissionSelection.Listable(Craft(4, kinds: MissionKind.Master)));
    }

    // ------------------------------------------------------------------ the board

    private static MissionRanking Ranked(params (CosmicMission Mission, Tier Tier, double Seconds)[] judged)
    {
        var byId = judged.ToDictionary(j => j.Mission.Id);
        return CosmicPicker.Rank(judged.Select(j => j.Mission), m => byId[m.Id].Tier == Tier.None && byId[m.Id].Seconds < 0 ? null
            : new Judgement(byId[m.Id].Tier, Basis.Estimated, "rotation", byId[m.Id].Seconds), _ => null);
    }

    [Fact]
    public void A_ticked_mission_that_reaches_gold_goes_before_better_paying_ones()
    {
        var ticked = Craft(1, credits: 10);
        var other = Craft(2, credits: 50);
        var pick = MissionSelection.Pick(Ranked((ticked, Tier.Gold, 120), (other, Tier.Gold, 60)), m => m.Id == 1);
        Assert.Equal(1u, pick.Choice!.Mission.Id);
        Assert.True(pick.Selected);
        Assert.Empty(pick.BelowGold);
    }

    [Fact]
    public void With_no_ticked_mission_on_the_board_the_best_other_one_is_taken_meanwhile()
    {
        var pick = MissionSelection.Pick(Ranked((Craft(2, credits: 50), Tier.Gold, 60), (Craft(3, credits: 10), Tier.Gold, 60)), m => m.Id == 1);
        Assert.Equal(2u, pick.Choice!.Mission.Id);
        Assert.False(pick.Selected);
    }

    [Fact]
    public void A_ticked_mission_short_of_gold_is_left_out_with_the_reason()
    {
        var silver = Craft(1);
        var pick = MissionSelection.Pick(Ranked((silver, Tier.Silver, 60), (Craft(2), Tier.Gold, 60)), m => m.Id == 1);
        Assert.Equal(2u, pick.Choice!.Mission.Id);
        var below = Assert.Single(pick.BelowGold);
        Assert.Equal(1u, below.Mission.Id);
        Assert.Contains("gold", below.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rotation", below.Reason);
    }

    [Fact]
    public void A_ticked_mission_only_silver_on_a_silver_board_is_still_short_of_gold()
    {
        var pick = MissionSelection.Pick(Ranked((Craft(1), Tier.Silver, 60), (Craft(2), Tier.Silver, 30)), m => m.Id == 1);
        Assert.Equal(2u, pick.Choice!.Mission.Id);
        Assert.Equal(1u, Assert.Single(pick.BelowGold).Mission.Id);
    }

    [Fact]
    public void A_ticked_mission_still_being_worked_out_is_not_called_short_of_gold()
    {
        var pick = MissionSelection.Pick(Ranked((Craft(1), Tier.None, -1), (Craft(2), Tier.Gold, 60)), m => m.Id == 1);
        Assert.Empty(pick.BelowGold);
    }

    // ------------------------------------------------------------------ what's left, and which class goes next

    [Fact]
    public void What_is_left_leaves_out_gold_unticked_short_of_gold_switched_off_and_closed_ranks()
    {
        var s = new MissionSelection();
        var missions = new[]
        {
            Craft(1),                                  // left
            Craft(2),                                  // gold already
            Craft(3),                                  // unticked
            Craft(4),                                  // can't reach gold this run
            Craft(5, kinds: MissionKind.Weather),      // its extra is off
            Craft(6, rank: MissionRank.EX),            // rank not open
            Craft(7, kinds: MissionKind.Critical),     // not listable
        };
        s.Set(3, golded: false, on: false);
        var left = MissionSelection.Remaining(missions, s, id => id == 2, new HashSet<uint> { 4 },
            m => m.Is(MissionKind.Weather) ? "off" : null, rank => rank != MissionRank.EX);
        Assert.Equal(new uint[] { 1 }, left.Select(m => m.Id));
    }

    [Fact]
    public void Classes_with_ticked_missions_left_go_first_and_take_turns_after_a_board_without_one()
    {
        var remaining = new Dictionary<uint, int> { [8] = 3, [9] = 0, [10] = 5, [11] = 1 };
        var misses = new Dictionary<uint, int> { [10] = 1 };
        var order = MissionSelection.OrderClasses(new uint[] { 8, 9, 10, 11 }, c => remaining[c], c => misses.GetValueOrDefault(c));
        Assert.Equal(new uint[] { 8, 11, 10 }, order);
    }

    // ------------------------------------------------------------------ review fixes

    [Fact]
    public void The_meanwhile_pick_never_is_a_ticked_mission_just_left_out_short_of_gold()
    {
        // A silver-only board where the ticked mission pays best: it's short of gold, so the other one is taken.
        var pick = MissionSelection.Pick(Ranked((Craft(1, credits: 50), Tier.Silver, 60), (Craft(2, credits: 10), Tier.Silver, 60)), m => m.Id == 1);
        Assert.Equal(1u, Assert.Single(pick.BelowGold).Mission.Id);
        Assert.Equal(2u, pick.Choice!.Mission.Id);
        Assert.False(pick.Selected);
    }

    [Fact]
    public void The_meanwhile_pick_prefers_a_master_mission_when_asked()
    {
        var mastery = Craft(5, credits: 1) with { Kinds = MissionKind.Master };
        var ranking = new MissionRanking(new[]
        {
            new MissionChoice(Craft(2, credits: 50), new Judgement(Tier.Gold, Basis.Estimated, "x", 60), 250, 15000),
            new MissionChoice(mastery, new Judgement(Tier.Bronze, Basis.Estimated, "x", 60), 1, 60, 1, 60),
        }, Array.Empty<SkippedMission>(), false);
        Assert.Equal(5u, MissionSelection.Pick(ranking, _ => false, isMastery: m => m.Id == 5).Choice!.Mission.Id);
        Assert.Equal(2u, MissionSelection.Pick(ranking, _ => false).Choice!.Mission.Id);
    }

    [Fact]
    public void The_meanwhile_pick_passes_over_a_master_mission_worth_nothing_to_the_goal()
    {
        var mastery = Craft(5, credits: 1) with { Kinds = MissionKind.Master };
        var ranking = new MissionRanking(new[]
        {
            new MissionChoice(Craft(2, credits: 50), new Judgement(Tier.Gold, Basis.Estimated, "x", 60), 250, 15000, 250, 15000),
            new MissionChoice(mastery, new Judgement(Tier.Bronze, Basis.Estimated, "x", 60), 1, 60, 0, 0),
        }, Array.Empty<SkippedMission>(), false);
        Assert.Equal(2u, MissionSelection.Pick(ranking, _ => false, isMastery: m => m.Id == 5).Choice!.Mission.Id);
    }

    [Fact]
    public void Ticked_missions_the_run_still_wont_take_are_counted_apart()
    {
        var s = new MissionSelection();
        var missions = new[] { Craft(1), Craft(2, rank: MissionRank.EX), Craft(3, rank: MissionRank.EX) };
        s.Set(3, golded: false, on: false);
        var blocked = MissionSelection.TickedButBlocked(missions, s, _ => false, m => m.Rank > MissionRank.A ? "EX left out" : null);
        Assert.Equal(new uint[] { 2 }, blocked.Select(m => m.Id));
    }

    [Fact]
    public void A_run_that_finds_no_ticked_mission_for_a_dozen_boards_stops_and_names_what_is_left()
    {
        Assert.False(MissionSelection.GivesUp(MissionSelection.BoardsBeforeGivingUp - 1));
        Assert.True(MissionSelection.GivesUp(MissionSelection.BoardsBeforeGivingUp));
        var left = Enumerable.Range(1, 7).Select(i => Craft((uint)i)).ToList();
        Assert.Equal("A: Mission 1, A: Mission 2, A: Mission 3, A: Mission 4, A: Mission 5 and 2 more", MissionSelection.Names(left));
        Assert.Equal("A: Mission 1", MissionSelection.Names(left.Take(1)));
    }

    // ------------------------------------------------------------------ from the 0.37.0 report: ticked weather missions passed over

    [Fact]
    public void A_tick_made_before_the_game_says_which_missions_are_on_gold_holds_while_the_mission_is_not_on_gold()
    {
        // Ticked on the page off the planet (gold unknown): on the planet it holds for a mission not on gold.
        var s = new MissionSelection();
        s.Set(1421, golded: null, on: true);
        Assert.True(s.IsSelected(1421, golded: false));
        s.Set(1421, golded: null, on: false);
        Assert.False(s.IsSelected(1421, golded: true));
        Assert.False(s.IsSelected(1421, golded: false));
    }

    [Fact]
    public void A_tick_set_before_gold_was_known_on_a_mission_already_on_gold_is_a_redo()
    {
        // Ticked off the planet; the first time the game says, the mission is already on gold: the player meant "again".
        var s = new MissionSelection();
        s.Set(1421, golded: null, on: true);
        s.Settle(id => id == 1421 ? true : null);
        Assert.Empty(s.TickedBeforeKnown);
        Assert.True(s.IsSelected(1421, golded: true));
        // The next gold clears it.
        s.GoldReached(1421);
        Assert.False(s.IsSelected(1421, golded: true));
    }

    [Fact]
    public void A_tick_set_before_gold_was_known_on_a_mission_not_on_gold_unticks_itself_on_a_later_gold()
    {
        var s = new MissionSelection();
        s.Set(1421, golded: null, on: true);
        s.Settle(id => id == 1421 ? false : null);
        Assert.Empty(s.TickedBeforeKnown);
        Assert.True(s.IsSelected(1421, golded: false));
        // Golded by hand later: it unticks itself, as the page promises.
        Assert.False(s.IsSelected(1421, golded: true));
    }

    [Fact]
    public void Ticks_whose_gold_is_still_unknown_wait_to_be_settled()
    {
        var s = new MissionSelection();
        s.Set(1421, golded: null, on: true);
        s.Settle(_ => null);
        Assert.Contains(1421u, s.TickedBeforeKnown);
        Assert.True(s.IsSelected(1421, golded: false));
    }

    [Fact]
    public void A_ticked_weather_mission_is_judged_with_the_weather_extra_off()
    {
        var weather = Craft(1421, classJob: 9, rank: MissionRank.EXPlus, kinds: MissionKind.Weather);
        var s = new MissionSelection();
        s.Set(weather.Id, golded: null, on: true);
        bool Ticked(CosmicMission m) => MissionSelection.Listable(m) && s.IsSelected(m.Id, golded: false);

        var sort = CosmicBoard.Sort(new uint[] { 1421 }, id => id == 1421 ? weather : null, 9,
            m => CosmicBoard.KindProblem(m, MissionKind.Master, noEx: false, new uint[] { 9 }, extrasOverridden: Ticked(m)));

        Assert.Equal(1421u, Assert.Single(sort.Candidates).Id);
    }

    [Fact]
    public void Ticked_missions_are_judged_first_so_their_rotations_are_worked_out_first()
    {
        var missions = new[] { Craft(1), Craft(2), Craft(3), Craft(4) };
        Assert.Equal(new uint[] { 3, 4, 1, 2 }, MissionSelection.TickedFirst(missions, m => m.Id >= 3).Select(m => m.Id));
    }

    [Fact]
    public void A_ticked_mission_still_being_worked_out_is_waited_for_a_while_then_passed_over()
    {
        var ticked = Craft(1394);
        var ranking = Ranked((ticked, Tier.None, -1), (Craft(1390, credits: 50), Tier.Gold, 60));
        Assert.Contains(ranking.Skipped, x => x.Mission.Id == 1394 && x.Reason == CosmicPicker.StillWorking);

        Assert.Equal(1394u, Assert.Single(MissionSelection.StillWorkingOn(ranking, m => m.Id == 1394)).Id);
        Assert.Empty(MissionSelection.StillWorkingOn(ranking, m => m.Id == 1390));
        Assert.True(MissionSelection.WaitsFor(ranking, m => m.Id == 1394, TimeSpan.FromSeconds(63)));
        Assert.False(MissionSelection.WaitsFor(ranking, m => m.Id == 1394, MissionSelection.TickedSolveLimit));
        Assert.False(MissionSelection.WaitsFor(ranking, m => m.Id == 1390, TimeSpan.FromSeconds(1)));
    }

    // ------------------------------------------------------------------ food and medicine for a ticked mission's gold

    private static Judgement J(Tier tier, string reason) => new(tier, Basis.Estimated, reason, 60);

    [Fact]
    public void A_ticked_mission_that_golds_without_food_eats_nothing()
    {
        var asked = false;
        var judged = MissionSelection.JudgeTicked(J(Tier.Gold, "full"), () => { asked = true; return J(Tier.Gold, "x"); });
        Assert.Equal(Tier.Gold, judged!.Judgement.Tier);
        Assert.False(judged.Eat);
        Assert.False(asked);
    }

    [Fact]
    public void A_ticked_mission_short_of_gold_is_judged_again_with_the_players_food_and_eats_it_when_that_golds()
    {
        var judged = MissionSelection.JudgeTicked(J(Tier.Silver, "best rotation reaches 17,201 of 24,100 quality"),
            () => J(Tier.Gold, "best rotation reaches full quality (24,100)"));
        Assert.Equal(Tier.Gold, judged!.Judgement.Tier);
        Assert.True(judged.Eat);
        Assert.Contains("food and medicine", judged.Judgement.Reason);
    }

    [Fact]
    public void A_ticked_mission_silver_without_food_and_gold_with_it_is_taken_with_food()
    {
        // The judgements as the owner's Voyager Resource Research came out offline with the report's CRP stats: 17,201
        // without, full quality with food, medicine and a Stellar Steady Hand charge.
        var judged = MissionSelection.JudgeTicked(J(Tier.Silver, "best rotation reaches 17,201 of 24,100 quality"),
            () => J(Tier.Gold, "best rotation reaches full quality (24,100)"));
        Assert.Equal(Tier.Gold, judged!.Judgement.Tier);
        Assert.True(judged.Eat);
    }

    [Fact]
    public void Still_short_with_food_it_says_what_food_reaches()
    {
        var judged = MissionSelection.JudgeTicked(J(Tier.Silver, "best rotation reaches 10,000 of 20,000 quality"),
            () => J(Tier.Silver, "best rotation reaches 15,000 of 20,000 quality"));
        Assert.Equal(Tier.Silver, judged!.Judgement.Tier);
        Assert.False(judged.Eat);
        Assert.Contains("10,000", judged.Judgement.Reason);
        Assert.Contains("15,000", judged.Judgement.Reason);
    }

    [Fact]
    public void Without_food_in_the_bags_a_short_judgement_says_what_would_raise_it()
    {
        var judged = MissionSelection.JudgeTicked(J(Tier.Silver, "best rotation reaches 17,201 of 24,100 quality"), null);
        Assert.False(judged!.Eat);
        Assert.Contains("food and medicine", judged.Judgement.Reason);
    }

    [Fact]
    public void A_judgement_still_being_worked_out_is_waited_for()
    {
        Assert.Null(MissionSelection.JudgeTicked(null, () => J(Tier.Gold, "x")));
        Assert.Null(MissionSelection.JudgeTicked(J(Tier.Silver, "x"), () => null));
        // Can't be finished at all: food is still tried, it may be what finishing takes.
        Assert.True(MissionSelection.JudgeTicked(J(Tier.None, "can't finish"), () => J(Tier.Gold, "x"))!.Eat);
    }

    // ------------------------------------------------------------------ master missions

    /// <summary>A miner's Tool Mastery mission as Auxesia's data has it: three objectives on text 312, scores 2,250 then 7,500 then open.</summary>
    private static CosmicMission MinerMastery(uint id, int credits = 60, int[]? bronzes = null)
    {
        MissionObjective Stage(int bronze) => new(312, GatherGoal.ToolMastery, 1, bronze, 4, new MissionMarker(-475, 135, 120),
            Array.Empty<MissionTarget>(), Array.Empty<uint>(), StellarAction.GreaterReach, 0) { BonusSeconds = 60 };
        var stages = (bronzes ?? new[] { 2250, 7500, 0 }).Select(Stage).ToArray();
        return new CosmicMission(id, "Auxesia Geological Research", Planet.Auxesia, 16, 0, MissionRank.EXPlus, MissionKind.Master, 120, 0, 0,
            Array.Empty<MissionStep>(), 0, 0, Array.Empty<MissionTarget>(), StellarAction.GreaterReach, 0,
            new MissionReward(credits, 40, 0, 52092, 120), Marker: stages[0].Marker, Objectives: stages);
    }

    [Fact]
    public void A_gatherers_master_mission_is_listed_but_not_one_with_broken_stages()
    {
        Assert.True(MissionSelection.Listable(MinerMastery(1619)));
        Assert.False(MissionSelection.Listable(MinerMastery(1620, bronzes: new[] { 2250, 0, 0 })));
    }

    [Fact]
    public void A_master_mission_is_done_in_full_once_both_score_targets_were_reached()
    {
        var m = MinerMastery(1619);
        Assert.Equal(MissionStanding.NotDone, MissionSelection.StandingOf(m, completed: false, golded: false, bestMasteryStage: 0));
        Assert.Equal(MissionStanding.Done, MissionSelection.StandingOf(m, completed: false, golded: false, bestMasteryStage: 1));
        Assert.Equal(MissionStanding.DoneInFull, MissionSelection.StandingOf(m, completed: false, golded: false, bestMasteryStage: CosmicMission.TopMasteryStage));
        // The game's own flags say nothing about the targets: done, never in full.
        Assert.Equal(MissionStanding.Done, MissionSelection.StandingOf(m, completed: true, golded: true, bestMasteryStage: 0));
    }

    [Fact]
    public void Other_missions_are_done_in_full_on_gold()
    {
        var m = Craft(1);
        Assert.Equal(MissionStanding.NotDone, MissionSelection.StandingOf(m, false, false, 0));
        Assert.Equal(MissionStanding.Done, MissionSelection.StandingOf(m, true, false, 0));
        Assert.Equal(MissionStanding.DoneInFull, MissionSelection.StandingOf(m, true, true, 0));
        Assert.Equal(MissionStanding.NotDone, MissionSelection.StandingOf(m, false, false, CosmicMission.TopMasteryStage));
    }

    [Fact]
    public void The_badge_says_how_far_a_mission_got_in_its_own_terms()
    {
        Assert.Null(MissionSelection.Badge(Craft(1), MissionStanding.NotDone, 0));
        Assert.Equal("Gold", MissionSelection.Badge(Craft(1), MissionStanding.DoneInFull, 0));
        Assert.Equal("Done, not on gold", MissionSelection.Badge(Craft(1), MissionStanding.Done, 0));
        var mastery = MinerMastery(1619);
        Assert.Equal("Both targets reached", MissionSelection.Badge(mastery, MissionStanding.DoneInFull, 2));
        Assert.Equal("First target reached", MissionSelection.Badge(mastery, MissionStanding.Done, 1));
        Assert.Equal("Done, score not noted", MissionSelection.Badge(mastery, MissionStanding.Done, 0));
    }

    [Fact]
    public void A_master_mission_short_of_its_top_stage_starts_ticked_and_reaching_it_unticks_it()
    {
        var s = new MissionSelection();
        var m = MinerMastery(1619);
        Assert.True(s.IsSelected(m.Id, MissionSelection.StandingOf(m, true, false, 1) == MissionStanding.DoneInFull));
        Assert.False(s.IsSelected(m.Id, MissionSelection.StandingOf(m, true, false, 2) == MissionStanding.DoneInFull));
        Assert.True(MissionSelection.ReachedInFull(m, Tier.None, m.Objectives![1].Bronze));
        Assert.False(MissionSelection.ReachedInFull(m, Tier.Gold, m.Objectives![1].Bronze - 1));
        Assert.True(MissionSelection.ReachedInFull(Craft(1), Tier.Gold, 0));
        Assert.False(MissionSelection.ReachedInFull(Craft(1), Tier.Silver, 99999));
    }

    [Fact]
    public void A_ticked_master_mission_on_the_board_is_taken_though_it_has_no_gold()
    {
        var mastery = MinerMastery(1619, credits: 1);
        var ranking = new MissionRanking(new[]
        {
            new MissionChoice(Craft(2, credits: 50), new Judgement(Tier.Gold, Basis.Estimated, "x", 60), 250, 15000, 250, 15000),
            new MissionChoice(mastery, new Judgement(Tier.Bronze, Basis.Estimated, "x", 60), 1, 60, 1, 60),
        }, Array.Empty<SkippedMission>(), false);

        var pick = MissionSelection.Pick(ranking, m => m.Id == 1619);

        Assert.Equal(1619u, pick.Choice!.Mission.Id);
        Assert.True(pick.Selected);
        Assert.Empty(pick.BelowGold);
    }

    [Fact]
    public void A_ticked_master_mission_left_brings_the_Tool_Mastery_tab_into_the_reading()
    {
        Assert.Equal(MissionKind.Chained | MissionKind.Weather | MissionKind.Time,
            MissionSelection.BoardKinds(MissionKind.None, selectedGoal: true, tickedMasteryLeft: false));
        Assert.Equal(MissionKind.Chained | MissionKind.Weather | MissionKind.Time | MissionKind.Master,
            MissionSelection.BoardKinds(MissionKind.None, selectedGoal: true, tickedMasteryLeft: true));
        Assert.Equal(MissionKind.Weather, MissionSelection.BoardKinds(MissionKind.Weather, selectedGoal: false, tickedMasteryLeft: true));
        Assert.Contains(BoardTab.Mastery, CosmicBoard.TabsToRead(MissionSelection.BoardKinds(MissionKind.None, true, true), Planet.Auxesia));
    }

    [Fact]
    public void A_ticked_master_mission_still_respects_leaving_out_EX_and_the_tool_stage()
    {
        var mastery = MinerMastery(1619);
        Assert.Equal(CosmicBoard.ExLeftOut, CosmicBoard.KindProblem(mastery, MissionKind.None, noEx: true, new uint[] { 16 }, extrasOverridden: true));
        Assert.Null(CosmicBoard.KindProblem(mastery, MissionKind.None, noEx: false, new uint[] { 16 }, extrasOverridden: true));
        Assert.NotNull(CosmicBoard.MasteryProblem(mastery, CosmicTools.FinalStage - 1));
    }

    [Fact]
    public void A_readable_partial_gathering_score_restores_the_default_tick_after_an_unread_report()
    {
        var m = MinerMastery(1619);
        var selection = new MissionSelection();
        selection.MasteryHistory.Report(1, m, 0);
        Assert.False(selection.IsSelected(1, m, true));

        selection.MasteryHistory.Report(1, m, m.Objectives![0].Bronze);
        Assert.True(selection.IsSelected(1, m, false));
    }

    [Fact]
    public void A_gatherers_master_reward_stays_at_the_base_values_until_a_reported_run_teaches_it()
    {
        var m = MinerMastery(1619, credits: 60);
        var record = new MissionRecord();
        record.BestMasteryStage = 1; // Existing reward records may carry a legacy mastery stage.
        Assert.Equal(60d, CosmicPicker.Credits(m, Tier.None, record));
        Assert.Equal(0d, CosmicPicker.Score(m, Tier.None, record));
        Assert.Equal(m.TimeLimitAt(uint.MaxValue), CosmicPicker.JudgeMastery(m, record).Seconds);
        record.AddMasteryReward(72, 300, 44);
        record.AddMasteryReward(84, 340, 52);
        Assert.Equal(78d, CosmicPicker.Credits(m, Tier.None, record));
        Assert.Equal(48d, CosmicPicker.Score(m, Tier.None, record));
        Assert.Equal(320d, CosmicPicker.JudgeMastery(m, record).Seconds);
        Assert.Equal(0, record.Runs[(int)Tier.Bronze]);
    }

    [Fact]
    public void A_mastery_run_notes_the_best_stage_it_reached()
    {
        var history = new CosmicMasteryHistory();
        var m = MinerMastery(1619);
        history.Report(1, m, m.Objectives![0].Bronze);
        Assert.Equal(1, history.Report(1, m, 0).BestStage);
        Assert.Equal(2, history.Report(1, m, m.Objectives[1].Bronze).BestStage);
    }

    [Fact]
    public void A_master_mission_whose_score_wasnt_read_counts_as_done_in_full_once_and_says_so()
    {
        var m = MinerMastery(1619);
        Assert.True(MissionSelection.ReachedInFull(m, Tier.None, 0));
        var history = new CosmicMasteryHistory();
        var unread = history.Report(1, m, 0);
        Assert.True(unread.Unread);
        Assert.Equal(MissionStanding.DoneInFull, unread.Standing(m, true, false));
        Assert.Equal("Done, score not read", MissionSelection.Badge(m, MissionStanding.DoneInFull, unread.BestStage, unread.Unread));
        // A later run whose score was read says what it really reached.
        var first = history.Report(1, m, m.Objectives![0].Bronze);
        Assert.False(first.Unread);
        Assert.Equal(MissionStanding.Done, first.Standing(m, true, false));
    }

    // ------------------------------------------------------------------ Stellar Steady Hand

    private static CosmicMission WithSteps(int charges, MissionTarget[] targets, params MissionStep[] steps)
        => new(1394, "Voyager Resource Research", Planet.Auxesia, 8, 0, MissionRank.EXPlus, MissionKind.Weather, 0, 700, 1500,
            steps, 48233, 5, targets, StellarAction.SteadyHand, charges, new MissionReward(20, 10, 0));

    [Fact]
    public void A_single_craft_gets_every_Steady_Hand_charge()
    {
        var m = WithSteps(2, new[] { new MissionTarget(52504, 1) }, new MissionStep(37987, 52504, 48233, 1, 1));
        Assert.Equal(new[] { 2 }, CosmicPicker.SteadyHandPerCraft(m, 2));
    }

    [Fact]
    public void Parts_made_first_get_no_Steady_Hand_and_the_final_item_keeps_the_charges()
    {
        var m = WithSteps(2, new[] { new MissionTarget(300, 1) },
            new MissionStep(1, 200, 48233, 2, 1), new MissionStep(2, 300, 200, 2, 1));
        Assert.Equal(new[] { 2, 1 }, CosmicPicker.Crafts(m));
        Assert.Equal(new[] { 0, 2 }, CosmicPicker.SteadyHandPerCraft(m, 2));
    }

    [Fact]
    public void A_final_item_crafted_more_than_once_is_judged_by_its_even_share()
    {
        var m = WithSteps(3, new[] { new MissionTarget(300, 2) }, new MissionStep(2, 300, 48233, 1, 1));
        Assert.Equal(new[] { 1 }, CosmicPicker.SteadyHandPerCraft(m, 3));
        Assert.Equal(new[] { 0 }, CosmicPicker.SteadyHandPerCraft(m, 1));
        Assert.Equal(new[] { 0 }, CosmicPicker.SteadyHandPerCraft(m, 0));
        Assert.Equal(new[] { true }, CosmicPicker.FinalSteps(m));
    }

    [Fact]
    public void When_crafting_the_first_final_crafts_take_the_odd_charges_so_none_is_left_unused()
    {
        // 3 charges over 2 crafts: 2 then 1; 1 charge over 2 crafts: 1 then 0.
        Assert.Equal(2, SteadyHandSplit.ForCraft(chargesLeft: 3, craftsLeft: 2));
        Assert.Equal(1, SteadyHandSplit.ForCraft(chargesLeft: 1, craftsLeft: 1));
        Assert.Equal(1, SteadyHandSplit.ForCraft(chargesLeft: 1, craftsLeft: 2));
        Assert.Equal(0, SteadyHandSplit.ForCraft(chargesLeft: 0, craftsLeft: 1));
        // A first craft that used less leaves the rest to the next.
        Assert.Equal(2, SteadyHandSplit.ForCraft(chargesLeft: 2, craftsLeft: 1));
        Assert.Equal(0, SteadyHandSplit.ForCraft(chargesLeft: -1, craftsLeft: 1));
    }

    [Fact]
    public void A_part_and_one_final_craft_give_the_part_nothing_and_the_final_craft_every_charge()
    {
        // Voyager-shaped: a part made first, then the final item once.
        var m = WithSteps(2, new[] { new MissionTarget(52504, 1) },
            new MissionStep(1, 200, 48233, 1, 1), new MissionStep(37987, 52504, 200, 1, 1));
        Assert.Equal(new[] { 1, 1 }, CosmicPicker.Crafts(m));
        Assert.Equal(new[] { 0, 2 }, CosmicPicker.SteadyHandPerCraft(m, 2));
        Assert.Equal(new[] { false, true }, CosmicPicker.FinalSteps(m));
    }
}
