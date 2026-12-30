using System;
using System.Linq;
using Newtonsoft.Json;
using Provenance.Core.Logic.Catalog;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public class CraftMasteryTests
{
    // The carpenter's Heavy Machinery Fuel Refinement and the weaver's Improved Captain's Suits, from Auxesia's sheets.
    private static CosmicMission Mission(uint id = 1395)
    {
        var carpentry = id == 1395;
        var captain = id == 1536;
        uint item = carpentry ? 52541u : captain ? 52557u : 52556u;
        uint recipe = carpentry ? 38198u : captain ? 38214u : 38213u;
        var action = captain ? StellarAction.SteadyHand : StellarAction.MaterialMiracle;
        var charges = captain ? 4 : 2;
        MissionObjective Stage(int score, int time) => new(309, GatherGoal.None, 1, score, 0, null,
            Array.Empty<MissionTarget>(), new[] { item }, action, charges) { BonusSeconds = time };
        return new CosmicMission(id, carpentry ? "Master: Heavy Machinery Fuel Refinement" : captain ? "Master: Improved Captain's Suits" : "Master: Improved Crew Suits",
            Planet.Auxesia, carpentry ? 8u : 13u, 0, MissionRank.EXPlus, MissionKind.Master, captain ? 240 : 300, 0, 0,
            new[] { new MissionStep(recipe, item, 48233, 1, 1) }, 48233, 999, new[] { new MissionTarget(item, 1) },
            action, charges, new MissionReward(captain ? 120 : 150, captain ? 80 : 100, 0, 52092, captain ? 240 : 300),
            Objectives: new[] { Stage(1000, 180), Stage(2500, captain ? 360 : 300), Stage(0, 0) });
    }

    [Theory]
    [InlineData(1395u)]
    [InlineData(1536u)]
    public void The_crafters_three_stage_mission_is_listed_ticked_and_passes_the_boards_final_tool_check(uint id)
    {
        var mission = Mission(id);
        var selected = new MissionSelection();
        Assert.True(MissionSelection.Listable(mission));
        Assert.StartsWith("Master: ", mission.Label);
        Assert.True(selected.IsSelected(id, false));
        var available = CosmicBoard.Sort(new[] { id }, _ => mission, mission.ClassJob,
            m => CosmicBoard.MasteryProblem(m, CosmicTools.FinalStage));
        Assert.Same(mission, Assert.Single(available.Candidates));
        Assert.NotNull(CosmicBoard.MasteryProblem(mission, CosmicTools.FinalStage - 1));
        Assert.NotNull(CosmicBoard.MasteryProblem(mission, null));
        Assert.True(mission.Mastery);
        Assert.Equal(0, mission.MasteryStage(999));
        Assert.Equal(1, mission.MasteryStage(1000));
        Assert.Equal(2, mission.MasteryStage(2500));
        Assert.False(MissionSelection.ReachedInFull(mission, Tier.Gold, 2499));
        Assert.True(MissionSelection.ReachedInFull(mission, Tier.None, 2500));
        var history = new CosmicMasteryHistory();
        Assert.Equal(MissionStanding.Done, history.Report(1, mission, 1000).Standing(mission, true, true));
        Assert.Equal(MissionStanding.DoneInFull, history.Report(1, mission, 2500).Standing(mission, true, false));
        Assert.False(MissionSelection.Listable(mission with { Objectives = mission.Objectives!.Take(2).ToArray() }));
        Assert.False(MissionSelection.Listable(mission with { Steps = Array.Empty<MissionStep>() }));
    }

    [Fact]
    public void The_mastery_board_counts_no_refill_and_each_new_queue_uses_the_current_balance()
    {
        var m = Mission(1536);
        RecipeInfo Lookup(MissionStep s) => new(s.RecipeId, s.ItemId, Job.Weaver, 100, 0, 1, true,
            [new Ingredient(s.IngredientId, s.IngredientAmount)]);
        var j = CosmicCraftPlan.Judge(m, null, _ => 1523, Lookup, (_, charges) =>
        {
            Assert.Equal(0, charges);
            return new(new uint[20], 10000, 20000);
        });
        Assert.True(j!.TargetsMastery);
        Assert.Equal(0, Assert.Single(CosmicCraftPlan.Batches(m, j.CraftPlan, Lookup, 0, 0)).SteadyHand);
        Assert.Equal(4, Assert.Single(CosmicCraftPlan.Batches(m, j.CraftPlan, Lookup, 4, 0)).SteadyHand);

        var miracle = Mission(1395);
        Assert.Equal(0, Assert.Single(CosmicCraftPlan.Batches(miracle, null, Lookup, 0, 0)).MaterialMiracle);
        Assert.Equal(2, Assert.Single(CosmicCraftPlan.Batches(miracle, null, Lookup, 0, 2)).MaterialMiracle);
    }

    [Fact]
    public void The_board_can_choose_a_workable_master_recipe_without_predicting_a_medal()
    {
        var m = Mission();
        var judgement = CosmicPicker.JudgeMastery(m, null);
        Assert.Equal(Tier.None, judgement.Tier);
        Assert.Contains("mastery", judgement.Reason);
        var silver = m with { Id = 1390, Kinds = MissionKind.None, Objectives = null };
        var normal = new Judgement(Tier.Silver, Basis.Estimated, "silver", 60);
        var ranking = CosmicPicker.Rank(new[] { silver, m }, x => x == m ? judgement : normal, _ => null);
        Assert.Equal(2, ranking.Choices.Count);
        Assert.Same(m, MissionSelection.Pick(ranking, x => x == m).Choice!.Mission);
        Assert.Same(m, CosmicPicker.Rank(new[] { m }, _ => judgement, _ => null, anyTier: true).Best!.Mission);
        var impossible = new Judgement(Tier.None, Basis.Estimated, "recipe cannot finish", 0);
        Assert.Empty(CosmicPicker.Rank(new[] { m }, _ => impossible, _ => null).Choices);
        Assert.False(MissionSelection.JudgeTicked(judgement, () => throw new Exception())!.Eat);
        Assert.True(MissionSelection.JudgeTicked(impossible, () => judgement)!.Eat);
    }

    [Fact]
    public void Repeated_crafts_wait_for_their_scores_and_stop_on_the_second_target()
    {
        var m = Mission(1536);
        var now = DateTime.UnixEpoch;
        var session = new CraftMasterySession(m, now, bothTargetsOnly: true);
        uint score = 0;
        for (var craft = 0; craft < 10; craft++)
        {
            Assert.Equal(MasteryCraftAction.Craft, session.Next(score, 180, true, now).Action);
            session.Started(score, now);
            now = now.AddSeconds(32);
            session.Finished(now);
            Assert.Equal(MasteryCraftAction.Wait, session.Next(score, 140, true, now).Action);
            score += 250;
            now = now.AddSeconds(1);
        }
        Assert.Equal(MasteryCraftAction.Report, session.Next(2500, 360, true, now).Action);
        Assert.Equal(2500u, session.Score);
        Assert.Equal(420, m.TimeLimitAt(1000));
        Assert.Equal(780, m.TimeLimitAt(2500));
    }

    [Theory]
    [InlineData(0u, MasteryCraftAction.Abandon)]
    [InlineData(1000u, MasteryCraftAction.Report)]
    public void A_craft_that_stops_adding_score_ends_with_the_reward_it_earned(uint score, MasteryCraftAction end)
    {
        var now = DateTime.UnixEpoch;
        var session = new CraftMasterySession(Mission(), now, bothTargetsOnly: true);
        session.Started(score, now);
        session.Finished(now.AddSeconds(50));
        Assert.Equal(MasteryCraftAction.Wait, session.Next(score, 150, true, now.AddSeconds(51)).Action);
        Assert.Equal(MasteryCraftAction.Wait, session.Next(score, 140, true, now.AddSeconds(60)).Action);
        Assert.Equal(end, session.Next(score, 130, true, now.AddSeconds(66)).Action);
    }

    [Fact]
    public void It_reports_a_partial_score_when_another_craft_would_outlast_the_clock_or_the_supplies()
    {
        var now = DateTime.UnixEpoch;
        var s = new CraftMasterySession(Mission(), now, bothTargetsOnly: true);
        s.Started(900, now);
        s.Finished(now.AddSeconds(85));
        Assert.Equal(MasteryCraftAction.Report, s.Next(1100, 80, true, now.AddSeconds(86)).Action);
        Assert.Equal(MasteryCraftAction.Report, s.Next(1100, 280, false, now.AddSeconds(86)).Action);
        var late = new CraftMasterySession(Mission(), now, bothTargetsOnly: true);
        Assert.Equal(MasteryCraftAction.Abandon, late.Next(999, 0, true, now).Action);
        Assert.Equal(MasteryCraftAction.Report, late.Next(1000, 0, true, now).Action);
        var rewards = new CraftMasterySession(Mission(), now, bothTargetsOnly: false);
        Assert.Equal(MasteryCraftAction.Craft, rewards.Next(2500, 280, true, now).Action);
    }

    [Fact]
    public void The_reward_is_learned_without_a_medal_and_only_a_read_second_target_clears_the_tick()
    {
        var m = Mission();
        var record = new MissionRecord();
        record.AddMasteryReward(125, 193, 340);
        Assert.Equal(0, record.Runs[(int)Tier.Gold]);
        Assert.Equal(0, record.Runs[(int)Tier.Bronze]);
        Assert.Equal(125d, CosmicPicker.Credits(m, Tier.None, record));
        Assert.Equal(340d, CosmicPicker.Score(m, Tier.None, record));
        Assert.Equal(193d, CosmicPicker.JudgeMastery(m, record).Seconds);
        var history = new CosmicMasteryHistory();
        history.Report(1, m, 1000);
        Assert.False(MissionSelection.ReachedInFull(m, Tier.None, 1000));
        var unread = history.Report(1, m, 0);
        Assert.False(MissionSelection.ReachedInFull(m, Tier.Gold, 0));
        Assert.Equal(MissionStanding.Done, unread.Standing(m, true, true));
        var full = history.Report(1, m, 2500);
        Assert.True(MissionSelection.ReachedInFull(m, Tier.None, 2500));
        Assert.Equal(MissionStanding.DoneInFull, full.Standing(m, true, false));
    }

    [Fact]
    public void A_craft_failure_allows_a_delayed_first_target_to_be_reported_and_never_queues_another_item()
    {
        var now = DateTime.UnixEpoch;
        var s = new CraftMasterySession(Mission(), now, bothTargetsOnly: true);
        s.Started(950, now);
        s.Finished(now.AddSeconds(42), "crafting stopped");
        Assert.Equal(MasteryCraftAction.Wait, s.Next(950, 25, true, now.AddSeconds(43)).Action);
        Assert.Equal((MasteryCraftAction.Report, "crafting stopped"), s.Next(1040, 205, true, now.AddSeconds(44)));
    }

    [Fact]
    public void A_resumed_mission_needs_a_readable_clock_and_a_stale_timer_cannot_extend_it_forever()
    {
        var now = DateTime.UnixEpoch;
        var m = Mission();
        var s = new CraftMasterySession(m, now, bothTargetsOnly: true);
        Assert.Equal(MasteryCraftAction.Wait, s.Next(0, null, true, now).Action);
        Assert.Equal(MasteryCraftAction.Leave, s.Next(0, null, true, now.AddSeconds(6)).Action);
        Assert.Equal(MasteryCraftAction.Report, s.Next(1000, null, true, now.AddSeconds(7)).Action);
        Assert.Equal(MasteryCraftAction.Craft, s.Next(1000, 180, true, now.AddSeconds(8)).Action);
        Assert.Equal(MasteryCraftAction.Report, s.Next(1000, 180, true, now.AddSeconds(480)).Action);
    }

    [Fact]
    public void The_selector_shows_an_unread_report_away_from_the_planet_and_a_blocked_requested_repeat()
    {
        var m = Mission();
        Assert.Equal(MissionStanding.Done, MissionSelection.StandingOf(m, false, false, 0, stageUnread: true));
        var ticks = new MissionSelection();
        ticks.Set(m.Id, true, true);
        Assert.Same(m, Assert.Single(MissionSelection.TickedButBlocked(new[] { m }, ticks, _ => true, _ => "second target missed")));
    }

    [Fact]
    public void The_same_selected_master_can_be_adopted_or_taken_with_its_extra_off()
    {
        var m = Mission();
        var ticks = new MissionSelection();
        string? Available(int? stage, bool noEx = false) => CosmicBoard.RunProblem(m, stage, MissionKind.None, noEx,
            [m.ClassJob], ticks.IsSelected(m.Id, false));
        Assert.Null(CosmicGoals.AdoptionProblem(m, [m.ClassJob], Available(CosmicTools.FinalStage) == null, true));
        Assert.NotNull(CosmicGoals.AdoptionProblem(m, [13], Available(CosmicTools.FinalStage) == null, true));
        Assert.NotNull(Available(CosmicTools.FinalStage - 1));
        Assert.NotNull(Available(null));
        Assert.NotNull(Available(CosmicTools.FinalStage, noEx: true));
        ticks.Set(m.Id, false, false);
        Assert.NotNull(Available(CosmicTools.FinalStage));
    }

    [Fact]
    public void The_masters_the_class_plan_counts_follow_the_final_tool_the_ticks_and_both_targets()
    {
        var m = Mission();
        var ticks = new MissionSelection();
        uint[] Masters(bool selected, int? tool, bool full) => selected
            ? ticks.AvailableMasters([m], tool, _ => full).ToArray() : [];
        Assert.Empty(Masters(false, CosmicTools.FinalStage, false));
        Assert.Empty(Masters(true, CosmicTools.FinalStage - 1, false));
        Assert.Equal([m.Id], Masters(true, CosmicTools.FinalStage, false));
        ticks.Set(m.Id, false, false);
        Assert.Empty(Masters(true, CosmicTools.FinalStage, false));
        ticks.Set(m.Id, false, true);
        Assert.Equal([m.Id], Masters(true, CosmicTools.FinalStage, false));
        Assert.Empty(Masters(true, CosmicTools.FinalStage, true));
        ticks.Set(m.Id, true, true);
        Assert.Equal([m.Id], Masters(true, CosmicTools.FinalStage, true));
    }

    [Fact]
    public void Preparation_rechecks_time_before_synthesis_and_honours_time_the_game_adds()
    {
        var now = DateTime.UnixEpoch;
        var late = new CraftMasterySession(Mission(), now, bothTargetsOnly: true);
        Assert.Equal(MasteryCraftAction.Craft, late.Next(1000, 85, true, now).Action);
        late.Started(1000, now);
        Assert.Equal(MasteryCraftAction.Report, late.BeforeSynthesis(1000, 50, 0, now.AddSeconds(35)).Action);
        var s = new CraftMasterySession(Mission(), now, bothTargetsOnly: true);
        s.Started(950, now);
        Assert.Equal(MasteryCraftAction.Craft, s.BeforeSynthesis(1050, 229, 90, now.AddSeconds(36)).Action);
        s.SynthesisStarted(now.AddSeconds(40));
        s.Finished(now.AddSeconds(85));
        Assert.Equal(MasteryCraftAction.Craft, s.Next(1300, 200, true, now.AddSeconds(86)).Action);
        s.Started(1300, now.AddSeconds(86));
        Assert.Equal(MasteryCraftAction.Craft, s.BeforeSynthesis(1300, 68, 0, now.AddSeconds(97)).Action);
        Assert.Equal(MasteryCraftAction.Report, s.BeforeSynthesis(1300, 59, 0, now.AddSeconds(98)).Action);
        Assert.Equal(MasteryCraftAction.Report, s.BeforeSynthesis(1300, 90, 90, now.AddSeconds(98)).Action);
        Assert.Equal(MasteryCraftAction.Report, s.BeforeSynthesis(2500, 360, 60, now.AddSeconds(99)).Action);
    }

    [Fact]
    public void A_craft_finishing_at_the_deadline_can_receive_its_score_and_extra_time()
    {
        var now = DateTime.UnixEpoch;
        var s = new CraftMasterySession(Mission(), now, bothTargetsOnly: true);
        s.Started(950, now);
        s.Finished(now.AddSeconds(50));
        Assert.Equal(MasteryCraftAction.Wait, s.Next(950, 4, true, now.AddSeconds(50)).Action);
        Assert.Equal(MasteryCraftAction.Craft, s.Next(1050, 183, true, now.AddSeconds(51)).Action);
        s.Started(1050, now.AddSeconds(52));
        s.Finished(now.AddSeconds(92));
        Assert.Equal(MasteryCraftAction.Report, s.Next(1050, 4, true, now.AddSeconds(92)).Action);
        var expired = new CraftMasterySession(Mission(), now, bothTargetsOnly: true);
        expired.Started(950, now);
        expired.Finished(now.AddSeconds(50));
        Assert.Equal(MasteryCraftAction.Wait, expired.Next(950, 0, false, now.AddSeconds(51)).Action);
        Assert.Equal(MasteryCraftAction.Wait, expired.Next(950, 0, false, now.AddSeconds(60)).Action);
        Assert.Equal(MasteryCraftAction.Abandon, expired.Next(950, 0, false, now.AddSeconds(66)).Action);
    }

    [Fact]
    public void Missing_mission_data_waits_and_an_unreported_end_or_replacement_honours_stop()
    {
        var now = DateTime.UnixEpoch;
        var id = new StellarSession(1, 200, Mission().Id, 8);
        var wait = new CosmicReadWait();
        var ended = id with { Mission = 0 };
        var other = id with { Mission = 1396 };
        Assert.Equal(StellarObservation.Wait, id.Observe(default, false, wait, now));
        Assert.Equal(StellarObservation.Active, id.Observe(id, true, wait, now.AddSeconds(1)));
        Assert.Equal(StellarObservation.Wait, id.Observe(default, false, wait, now.AddSeconds(2)));
        Assert.Equal(StellarObservation.Unavailable, id.Observe(default, false, wait, now.AddSeconds(63)));
        var expiry = id.Observe(ended, true, wait, now.AddSeconds(64));
        var changed = id.Observe(other, true, wait, now.AddSeconds(65));
        Assert.Equal(StellarObservation.Expired, expiry);
        Assert.Equal(StellarObservation.Changed, changed);
        Assert.True(CraftMasterySession.StopWhenGone(expiry, stopRequested: true, reportSent: false));
        Assert.True(CraftMasterySession.StopWhenGone(changed, stopRequested: true, reportSent: false));
        Assert.False(CraftMasterySession.StopWhenGone(expiry, stopRequested: false, reportSent: false));
        Assert.False(CraftMasterySession.StopWhenGone(expiry, stopRequested: true, reportSent: true));
    }

    [Fact]
    public void The_selector_captures_manual_gold_and_mastery_progress_once_per_row_and_discards_old_context()
    {
        var m = Mission();
        var basic = m with { Id = 1300, Kinds = MissionKind.None, Gold = 100, Objectives = null };
        var bronze = basic with { Id = 1301 };
        var otherPlanet = basic with { Id = 200, Planet = Planet.Oizys };
        var journal = new CosmicMasteryHistory();
        var reads = 0;
        var snapshot = MissionSelectionSnapshot.Capture(1, 200, -1, Planet.Auxesia, true, [m, basic, bronze, otherPlanet],
            id => { reads++; return (id == bronze.Id, id != bronze.Id); }, journal);
        Assert.True(snapshot.Matches(1, 200, -1, true));
        Assert.False(snapshot.Matches(2, 200, -1, true));
        Assert.False(snapshot.Matches(1, 201, -1, true));
        Assert.False(snapshot.Matches(1, 200, (int)Planet.Oizys, true));
        Assert.False(snapshot.Matches(1, 200, -1, false));
        var rows = snapshot.For(m.ClassJob);
        Assert.Equal(3, rows.Count);
        var manual = Assert.Single(rows, r => r.Mission == m);
        Assert.Equal(MissionStanding.Done, manual.Standing);
        Assert.False(manual.Full);
        Assert.True(Assert.Single(rows, r => r.Mission == basic).Full);
        Assert.Equal(MissionStanding.Done, Assert.Single(rows, r => r.Mission == bronze).Standing);
        Assert.Equal(3, reads);
        journal.Report(1, m, 2500);
        Assert.False(manual.Full);
        var away = MissionSelectionSnapshot.Capture(1, 300, -1, Planet.Auxesia, false, [m, basic],
            _ => throw new InvalidOperationException("flags unavailable"), journal);
        Assert.True(Assert.Single(away.For(m.ClassJob), r => r.Mission == m).Full);
        Assert.Null(Assert.Single(away.For(m.ClassJob), r => r.Mission == basic).KnownFull);
        var other = MissionSelectionSnapshot.Capture(2, 200, -1, Planet.Auxesia, true, [m, basic],
            _ => (false, false), journal);
        Assert.All(other.For(m.ClassJob), row => Assert.Equal(MissionStanding.NotDone, row.Standing));
    }

    [Fact]
    public void Reports_and_manual_ticks_belong_to_the_character_and_mission_after_reloading_away_from_a_planet()
    {
        const ulong first = 41, second = 82;
        var suits = Mission(1535);
        var captains = Mission(1536);
        var selection = new MissionSelection();
        selection.Set(suits.Id, true, true); // A saved explicit choice from before character-scoped Master records.
        selection.MasteryHistory.Report(first, suits, 2500);
        selection.MasteryHistory.Report(first, captains, 1000);
        var other = selection.MasteryHistory.For(second, suits.Id);
        Assert.Equal(MissionStanding.NotDone, other.Standing(suits));
        Assert.Equal(MissionStanding.Done, other.Standing(suits, completed: true, golded: true));
        Assert.True(selection.IsSelected(second, suits, false));
        Assert.False(selection.IsSelected(first, suits, true));

        selection.Set(second, suits, false, false);
        selection.Set(first, suits, true, true);
        selection.MasteryHistory.Report(second, suits, 0);
        Assert.True(selection.MasteryHistory.For(second, suits.Id).Unread);
        Assert.False(selection.MasteryHistory.For(first, suits.Id).Unread);
        Assert.True(selection.IsSelected(first, suits, true));
        Assert.False(selection.IsSelected(second, suits, false));
        selection.Set(second, suits, false, true);
        selection.MasteryHistory.Report(first, suits, 2500);
        Assert.True(selection.IsSelected(second, suits, false));
        Assert.False(selection.IsSelected(first, suits, true));
        selection.MasteryHistory.Report(second, suits, 1050);

        var saved = DalamudConfigJson.Reload(selection);
        MissionSelectionRow[] Offline(ulong owner) => MissionSelectionSnapshot.Capture(owner, 300, -1, Planet.Auxesia, false, [suits, captains],
            _ => throw new InvalidOperationException(), saved.MasteryHistory).For(suits.ClassJob).ToArray();
        Assert.Equal([MissionStanding.DoneInFull, MissionStanding.Done], Offline(first).Select(r => r.Standing));
        Assert.Equal([MissionStanding.Done, MissionStanding.NotDone], Offline(second).Select(r => r.Standing));
        bool Full(ulong owner, CosmicMission m) => saved.MasteryHistory.For(owner, m.Id).Standing(m) == MissionStanding.DoneInFull;
        Assert.Empty(saved.AvailableMasters([suits], CosmicTools.FinalStage, m => Full(first, m), first));
        Assert.Equal([suits.Id], saved.AvailableMasters([suits], CosmicTools.FinalStage, m => Full(second, m), second));
    }

    [Fact]
    public void Legacy_mastery_goes_once_to_the_first_loaded_character_including_explicit_ticks()
    {
        var m = Mission(1535);
        var other = Mission(1536);
        var selection = new MissionSelection();
        selection.Set(m.Id, true, true);
        selection.Set(other.Id, false, false);
        selection.Set(99, false, false);
        var records = new System.Collections.Generic.Dictionary<uint, MissionRecord>
        {
            [m.Id] = new() { BestMasteryStage = 2 },
            [other.Id] = new() { MasteryScoreUnread = true },
        };
        Assert.False(selection.ImportMastery(0, [m, other], records));
        Assert.False(selection.ImportMastery(41, [], records));
        Assert.True(selection.ImportMastery(41, [m, other], records));
        var saved = JsonConvert.DeserializeObject<MissionSelection>(JsonConvert.SerializeObject(selection))!;
        Assert.False(saved.ImportMastery(82, [m, other], records));
        Assert.Equal(2, saved.MasteryHistory.For(41, m.Id).BestStage);
        Assert.True(saved.MasteryHistory.For(41, other.Id).Unread);
        Assert.True(saved.IsSelected(41, m, true));
        Assert.False(saved.IsSelected(41, other, false));
        Assert.Equal(default, saved.MasteryHistory.For(82, m.Id));
        Assert.False(saved.IsSelected(82, m, true));
        Assert.True(saved.IsSelected(82, other, false));
        Assert.False(saved.IsSelected(99, false));
        saved.MasteryHistory.Report(41, m, 2500);
        Assert.False(saved.ImportMastery(41, [m, other], records));
        Assert.False(saved.IsSelected(41, m, true));
    }

    [Fact]
    public void Importing_older_shared_progress_keeps_a_characters_newer_result_and_choice_after_reload()
    {
        var completed = Mission(1535);
        var declined = Mission(1536);
        var selection = JsonConvert.DeserializeObject<MissionSelection>("""{"Ticked":[1535,1536]}""")!;
        selection.MasteryHistory.Report(41, completed, 2500);
        selection.Set(41, declined, false, false);
        var records = new System.Collections.Generic.Dictionary<uint, MissionRecord>
        {
            [completed.Id] = new() { BestMasteryStage = 1, MasteryScoreUnread = true },
        };

        Assert.True(selection.ImportMastery(41, [completed, declined], records));
        var saved = DalamudConfigJson.Reload(selection);

        var progress = saved.MasteryHistory.For(41, completed.Id);
        Assert.Equal(2, progress.BestStage);
        Assert.False(progress.Unread);
        Assert.False(saved.IsSelected(41, completed, true));
        Assert.False(saved.IsSelected(41, declined, false));
        Assert.False(saved.ImportMastery(82, [completed, declined], records));
        Assert.True(saved.IsSelected(82, declined, false));
        Assert.Equal(default, saved.MasteryHistory.For(82, completed.Id));
    }

    [Fact]
    public void Unowned_legacy_scores_stay_in_the_save_without_completing_a_character_s_mission()
    {
        var m = Mission(1535);
        var old = JsonConvert.DeserializeObject<MissionRecord>("""{"BestMasteryStage":2,"MasteryScoreUnread":true,"Runs":[1,0,0,0],"Credits":[150,0,0,0]}""")!;
        Assert.Equal(2, old.BestMasteryStage);
        Assert.True(old.MasteryScoreUnread);
        Assert.Equal(150, CosmicPicker.Credits(m, Tier.None, old));
        var selection = JsonConvert.DeserializeObject<MissionSelection>("""{"Ticked":[1535],"Unticked":[]}""")!;
        foreach (var owner in new ulong[] { 0, 1, 2 })
        {
            var history = selection.MasteryHistory.For(owner, m.Id);
            Assert.Equal(MissionStanding.NotDone, history.Standing(m));
            Assert.Equal(MissionStanding.Done, history.Standing(m, completed: true));
            Assert.True(selection.IsSelected(owner, m, false));
        }
    }

    [Fact]
    public void Only_a_Master_craft_on_objective_text_309_is_a_crafters_Tool_Mastery_mission()
    {
        var m = Mission();
        Assert.True(m.Mastery);
        Assert.Null(m.WorkProblem);
        var otherText = m with { Objectives = m.Objectives!.Select(o => o with { Text = 308 }).ToArray() };
        Assert.False(otherText.Mastery);
        Assert.NotNull(otherText.WorkProblem);
        Assert.False(MissionSelection.Listable(otherText));
        var ordinary = m with { Kinds = MissionKind.None };
        Assert.False(ordinary.Mastery);
        Assert.Null(ordinary.WorkProblem);
        // A gatherer's Master-flagged row without a mastery objective keeps the rules it had: no new work problem.
        var gatherer = m with
        {
            Steps = Array.Empty<MissionStep>(),
            Objectives = new[] { new MissionObjective(101, GatherGoal.Items, 1, 100, 0, null, Array.Empty<MissionTarget>(), Array.Empty<uint>(), StellarAction.None, 0) },
        };
        Assert.False(gatherer.Mastery);
        Assert.Null(gatherer.WorkProblem);
    }

    [Theory]
    [InlineData(" Master: Improved Captain's Suits", "Master: Improved Captain's Suits")]
    [InlineData("MEISTER: Verbesserte Kapitänsanzüge", "MEISTER: Verbesserte Kapitänsanzüge")]
    [InlineData("EX+: Data Entry Paper", "Data Entry Paper")]
    [InlineData("EX: Data Entry Paper ", "Data Entry Paper")]
    [InlineData(" Data Entry Paper", "Data Entry Paper")]
    public void Mission_names_lose_the_sync_glyph_and_the_EX_rank_but_keep_the_Master_title(string raw, string clean)
        => Assert.Equal(clean, CosmicMission.CleanName(raw));

    [Fact]
    public void A_Master_craft_is_judged_without_Steady_Hand_a_later_craft_may_not_have()
    {
        var master = Mission(1536);
        Assert.Equal(StellarAction.SteadyHand, master.Action);
        Assert.Equal(0, CosmicPicker.JudgedSteadyHand(master));
        Assert.Equal(4, CosmicPicker.JudgedSteadyHand(master with { Kinds = MissionKind.None, Objectives = null }));
        Assert.Equal(0, CosmicPicker.JudgedSteadyHand(Mission(1395) with { Kinds = MissionKind.None, Objectives = null }));
    }

    [Fact]
    public void A_recipe_without_a_supplied_item_never_runs_out_of_supplies()
    {
        var m = Mission();
        Assert.True(CraftMasterySession.HasSupplies(m with { SuppliedItem = 0 }, _ => throw new InvalidOperationException("no bag read needed")));
        Assert.False(CraftMasterySession.HasSupplies(m, _ => 0));
        Assert.True(CraftMasterySession.HasSupplies(m, item => item == m.SuppliedItem ? 1 : 0));
    }

    [Fact]
    public void The_runs_time_limit_reports_a_reached_target_and_otherwise_leaves_the_mission_running()
    {
        var now = DateTime.UnixEpoch;
        var s = new CraftMasterySession(Mission(), now, bothTargetsOnly: true);
        Assert.Equal(MasteryCraftAction.Stop, s.Next(400, 200, true, now, runOver: true).Action);
        s.Started(400, now);
        s.Finished(now.AddSeconds(40));
        // A score still on its way is awaited first: it may bring the first target.
        Assert.Equal(MasteryCraftAction.Wait, s.Next(400, 150, true, now.AddSeconds(41), runOver: true).Action);
        Assert.Equal(MasteryCraftAction.Report, s.Next(1100, 150, true, now.AddSeconds(42), runOver: true).Action);
        var before = new CraftMasterySession(Mission(), now, bothTargetsOnly: true);
        before.Started(0, now);
        Assert.Equal(MasteryCraftAction.Stop, before.BeforeSynthesis(0, 200, 30, now.AddSeconds(5), runOver: true).Action);
    }

    [Fact]
    public void An_expiry_during_a_synthesis_waits_a_bounded_time_for_the_window_to_close()
    {
        var now = DateTime.UnixEpoch;
        var s = new CraftMasterySession(Mission(), now, bothTargetsOnly: true);
        Assert.Equal(MasteryExpiry.Proceed, s.Expired(false, now));
        Assert.Equal(MasteryExpiry.FinishCraft, s.Expired(true, now.AddSeconds(1)));
        Assert.Equal(MasteryExpiry.FinishCraft, s.Expired(true, now.AddSeconds(90)));
        Assert.Equal(MasteryExpiry.GiveUp, s.Expired(true, now.AddSeconds(92)));
        Assert.Equal(MasteryExpiry.Proceed, s.Expired(false, now.AddSeconds(93)));
    }
}
