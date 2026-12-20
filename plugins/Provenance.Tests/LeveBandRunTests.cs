using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Levequests.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LeveBandRunTests
{
    private const uint Crp = 8, Cul = 15;

    private static LeveInfo Leve(uint id, int level, uint exp = 1000, int cost = 1, uint job = Crp)
        => new(id, job, level, [new LeveSlot(5000 + id, 1, false)], 1, cost, exp, 100);

    private static LeveListing At(LeveInfo leve, uint counter = 1) => new(leve, counter);

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(50)]
    [InlineData(60)]
    [InlineData(90)]
    [InlineData(98)]
    public void A_leve_at_each_boundary_level_falls_in_exactly_one_band(int level)
    {
        var bands = new[] { 1, 10, 20, 30, 40, 50, 60, 70, 80, 90 };
        var leve = At(Leve(1, level));
        Assert.Single(bands, b => LeveDoable.InBand(leve.Leve, b));
    }

    [Theory]
    [InlineData(CounterAccess.Unknown, 50, RecipeState.Ready, LeveDoability.Unknown)]
    [InlineData(CounterAccess.Locked, 50, RecipeState.Ready, LeveDoability.Locked)]
    [InlineData(CounterAccess.Open, 40, RecipeState.Ready, LeveDoability.TooHigh)]
    [InlineData(CounterAccess.Open, 50, RecipeState.NeedsBook, LeveDoability.NeedsBook)]
    [InlineData(CounterAccess.Open, 50, RecipeState.NoRecipe, LeveDoability.NoRecipe)]
    [InlineData(CounterAccess.Open, 50, RecipeState.Ready, LeveDoability.Doable)]
    [InlineData(CounterAccess.ProbablyOpen, 50, RecipeState.Ready, LeveDoability.Doable)]
    [InlineData(CounterAccess.Unreachable, 50, RecipeState.Ready, LeveDoability.Unreachable)]
    public void One_rule_says_whether_a_leve_can_be_done_and_why_not(CounterAccess access, int level, RecipeState recipe, LeveDoability expected)
        => Assert.Equal(expected, LeveDoable.Of(At(Leve(1, 45)), level, _ => access, _ => recipe));

    [Fact]
    public void Large_scale_leves_count_as_doable_only_with_the_setting_on_in_every_view()
    {
        var large = new LeveListing(Leve(1, 50, cost: 10), 1);
        Assert.Equal(LeveDoability.LargeScaleOff, LeveDoable.Of(large, 55, _ => CounterAccess.Open, _ => RecipeState.Ready, largeScale: false));
        Assert.Equal(LeveDoability.Doable, LeveDoable.Of(large, 55, _ => CounterAccess.Open, _ => RecipeState.Ready, largeScale: true));
        var row = LeveBandSummary.For(Crp, 55, [large], _ => CounterAccess.Open, _ => RecipeState.Ready, _ => true, largeScale: false).Single();
        Assert.Equal(0, row.Doable);
        Assert.Equal(1, row.LargeOff);
        Assert.False(LeveOffer.Available(Crp, 55, [large], _ => CounterAccess.Open, _ => RecipeState.Ready, 10, 0, [], largeScale: false));
    }

    private static LeveBandPick Pick(IEnumerable<LeveListing> leves, int level = 55, int band = 50, int target = 0, int spendable = 10,
        IEnumerable<JournalLeve>? journal = null, Func<LeveInfo, bool>? ready = null, bool largeScale = false, IReadOnlySet<uint>? finished = null)
        => LeveBandRun.Next(Crp, band, level, target, leves.ToList(), _ => CounterAccess.Open, _ => RecipeState.Ready,
            journal ?? [], spendable, ready ?? (_ => true), largeScale, finished);

    [Fact]
    public void Best_experience_per_allowance_goes_first()
    {
        var pick = Pick([At(Leve(1, 50, exp: 1000)), At(Leve(2, 52, exp: 3000)), At(Leve(3, 54, exp: 2000))]);
        Assert.Equal(2u, pick.Leve!.Id);
        Assert.Equal(BandStop.None, pick.Stop);
    }

    [Fact]
    public void A_journal_leve_of_the_class_is_finished_first_without_a_spend_others_are_left()
    {
        var mine = Leve(4, 50, exp: 10);
        var other = Leve(5, 50, exp: 99999, job: Cul);
        var pick = Pick([At(Leve(2, 52, exp: 3000)), At(mine), At(other)],
            journal: [new JournalLeve(5, Cul), new JournalLeve(4, Crp)], spendable: 0);
        Assert.Equal(4u, pick.Leve!.Id);
        Assert.True(pick.Adopted);
    }

    [Fact]
    public void Leves_outside_the_band_or_above_the_level_or_not_ready_are_passed_over()
    {
        var pick = Pick([At(Leve(1, 45, exp: 9000)), At(Leve(2, 58, exp: 9000)), At(Leve(3, 52, exp: 8000)), At(Leve(4, 50, exp: 100))],
            level: 55, ready: l => l.Id != 3);
        Assert.Equal(4u, pick.Leve!.Id);
    }

    [Fact]
    public void Large_scale_only_when_switched_on()
    {
        var large = Leve(1, 50, exp: 90000, cost: 10);
        Assert.Equal(2u, Pick([At(large), At(Leve(2, 50))], spendable: 20).Leve!.Id);
        Assert.Equal(1u, Pick([At(large), At(Leve(2, 50))], spendable: 20, largeScale: true).Leve!.Id);
    }

    [Fact]
    public void The_run_ends_at_the_class_target()
        => Assert.Equal(BandStop.TargetReached, Pick([At(Leve(1, 50))], level: 56, target: 56).Stop);

    [Fact]
    public void The_run_ends_when_the_limit_is_spent()
        => Assert.Equal(BandStop.Budget, Pick([At(Leve(1, 50))], spendable: 0).Stop);

    [Fact]
    public void The_run_ends_when_nothing_in_the_band_can_be_done()
        => Assert.Equal(BandStop.NothingDoable, Pick([At(Leve(1, 50))], ready: _ => false).Stop);

    [Fact]
    public void The_next_leve_of_a_band_run_keeps_what_the_run_spent()
    {
        var state = new LeveRunState { Leve = 1, Cost = 1, Limit = 5, Spent = 3, ChosenSets = 3, ConfirmedSets = 3, Accepted = true, Adopted = true, Band = 50 };
        state.NextLeve(Leve(2, 52, cost: 1));
        Assert.Equal(2u, state.Leve);
        Assert.Equal(3, state.Spent);
        Assert.Equal(5, state.Limit);
        Assert.Equal(0, state.ConfirmedSets);
        Assert.Equal(1, state.ChosenSets);
        Assert.False(state.Accepted);
        Assert.False(state.Adopted);
        Assert.Equal(LevePending.None, state.Pending);
        Assert.Equal(50, state.Band);
    }

    [Fact]
    public void A_journal_leve_outside_the_band_is_left_with_the_reason_and_not_run()
    {
        var outside = Leve(4, 45, exp: 10);
        var pick = Pick([At(Leve(2, 52)), At(outside)], journal: [new JournalLeve(4, Crp)]);
        Assert.Equal(2u, pick.Leve!.Id);
        Assert.Contains(pick.Left, l => l.Leve.Id == 4 && l.Reason == LeftReason.OtherBand);
    }

    [Fact]
    public void A_large_scale_journal_leve_with_the_setting_off_is_left_with_the_reason()
    {
        var large = Leve(4, 50, cost: 10);
        var pick = Pick([At(Leve(2, 52)), At(large)], journal: [new JournalLeve(4, Crp)], largeScale: false);
        Assert.Equal(2u, pick.Leve!.Id);
        Assert.Contains(pick.Left, l => l.Leve.Id == 4 && l.Reason == LeftReason.LargeScaleOff);
    }

    [Fact]
    public void The_leve_just_finished_is_never_picked_again_even_while_the_journal_still_lists_it()
    {
        var done = new HashSet<uint> { 2 };
        var pick = Pick([At(Leve(2, 52, exp: 9000)), At(Leve(3, 50, exp: 100))], journal: [new JournalLeve(2, Crp)], finished: done);
        Assert.Equal(3u, pick.Leve!.Id);
        Assert.False(pick.Adopted);
    }

    [Fact]
    public void The_gil_a_run_spent_carries_over_continue_and_the_next_leve_of_a_band()
    {
        var state = new LeveRunState { Band = 50 };
        state.SpendGil(before: 10_000, after: 7_000);
        Assert.Equal(3_000, state.GilSpent);
        Assert.Equal(2_000, state.GilLeft(5_000));
        state.SpendGil(before: 7_000, after: 9_000); // a reward came in: never a negative spend
        Assert.Equal(3_000, state.GilSpent);
        state.NextLeve(Leve(2, 52));
        Assert.Equal(3_000, state.GilSpent);
        Assert.Null(state.GilLeft(0));              // no limit set
        Assert.Equal(0, new LeveRunState { GilSpent = 6_000 }.GilLeft(5_000));
    }

    [Fact]
    public void A_pass_cut_short_by_a_logout_still_counts_its_gil_once_on_Continue()
    {
        var state = new LeveRunState();
        state.BeginGilPass(10_000);
        Assert.True(state.GilPassOpen);
        // The plugin unloads mid-pass; the saved state still has the pass open. Continue (or Stop) settles it once.
        state.EndGilPass(8_500);
        state.EndGilPass(1_000);
        Assert.Equal(1_500, state.GilSpent);
        Assert.False(state.GilPassOpen);
    }

    [Fact]
    public void A_purchase_mid_pass_is_counted_at_once_and_not_again_at_the_end()
    {
        var state = new LeveRunState();
        state.BeginGilPass(10_000);
        state.GilCheckpoint(9_000);   // a purchase went through
        Assert.Equal(1_000, state.GilSpent);
        state.EndGilPass(8_000);
        Assert.Equal(2_000, state.GilSpent);
    }

    [Theory]
    [InlineData(5_000, 1_000, 4_000)]
    [InlineData(5_000, 6_000, 0)]
    public void The_production_cap_is_what_the_run_may_still_spend(int limit, long spent, long left)
        => Assert.Equal(left, new LeveRunState { GilSpent = spent }.GilLeft(limit));

    [Fact]
    public void Every_doable_leve_of_the_band_done_in_this_run_ends_it_with_that_reason()
    {
        var pick = Pick([At(Leve(2, 52)), At(Leve(3, 50))], finished: new HashSet<uint> { 2, 3 });
        Assert.Equal(BandStop.AllDone, pick.Stop);
    }

    [Theory]
    [InlineData(50, 1, true, true)]
    [InlineData(45, 1, true, false)]   // other band
    [InlineData(50, 10, false, false)] // large-scale, switched off
    [InlineData(50, 10, true, true)]
    [InlineData(58, 1, true, false)]   // above the level (55)
    public void A_journal_leve_is_taken_over_by_the_band_run_only_under_the_same_rule(int level, int cost, bool largeScale, bool adoptable)
        => Assert.Equal(adoptable, LeveBandRun.Adoptable(Leve(4, level, cost: cost), band: 50, level: 55, largeScale, _ => RecipeState.Ready));
}
