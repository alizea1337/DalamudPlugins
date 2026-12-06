using System;
using System.Collections.Generic;
using System.Linq;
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
}
