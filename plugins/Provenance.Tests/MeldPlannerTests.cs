using System;
using System.Linq;
using System.Threading;
using Provenance.Core.Logic.Character;
using Xunit;

namespace Provenance.Tests;

public class MeldPlannerTests
{
    private static MeldMateria Materia(uint id, int stat, int value, int level = 1, bool firstOnly = false)
        => new(id, stat, value, level, firstOnly ? [17, 0, 0, 0] : [17, 10, 7, 5], firstOnly ? [12, 0, 0, 0] : [12, 6, 3, 2]);

    [Fact]
    public void Combined_targets_get_the_best_feasible_set_even_when_the_three_totals_compete()
    {
        var choices = new[] { Materia(1, 0, 11), Materia(2, 1, 8), Materia(3, 2, 5) };
        MeldPiece[] pieces = [
            new(0, 101, 0, false, 100, 1, false, new(9, 8, 1), [1]),
            new(1, 102, 1, false, 100, 1, false, new(11, 7, 5), [3]),
            new(3, 103, 2, false, 100, 1, false, new(8, 8, 2), []),
            new(4, 104, 3, false, 100, 1, false, new(4, 8, 5), []),
        ];
        var before = new MeldStats(109, 100, 105);
        var weights = MeldPlanner.Weights(8);
        foreach (var target in new[] { new MeldStats(115, 114, 105), new(119, 116, 104), new(134, 127, 115), default })
        {
            (int, int) Rank(MeldStats s) => (s.Min(target).Score(weights), s.Score(weights));
            var expected = (0, 0);
            // Enumerate all 3^4 full sets independently. No slot can be left empty to improve these totals.
            for (var pattern = 0; pattern < 81; pattern++)
            {
                var score = new MeldStats(100, 100, 100);
                var code = pattern;
                foreach (var p in pieces)
                {
                    var m = choices[code % 3];
                    code /= 3;
                    score = score.With(m.Stat, score[m.Stat] + Math.Min(p.Room[m.Stat], m.Value));
                }
                if (Rank(score).CompareTo(expected) > 0) expected = Rank(score);
            }
            Assert.Equal(expected, Rank(MeldPlanner.Build(8, before, pieces, choices, target).After));
        }
    }

    [Fact]
    public void A_full_crafting_set_can_trade_stats_across_advanced_slots()
    {
        var pieces = Enumerable.Range(0, 12).Select(i =>
            new MeldPiece(i, (uint)(100 + i), i, true, 700, i < 7 ? 2 : 1, true,
                new(42 + i, 34 - i, 15 + i % 3), [])).ToArray();
        MeldMateria[] materia = [Materia(1, 0, 33, firstOnly: true), Materia(2, 0, 22),
            Materia(3, 1, 23, firstOnly: true), Materia(4, 1, 15), Materia(5, 2, 11, firstOnly: true), Materia(6, 2, 9)];
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var result = MeldPlanner.Build(8, default, pieces, materia, new(540, 200, 150), cancel.Token);
        Assert.Equal(12, result.Items.Length);
        Assert.True(result.Complete);
        Assert.Equal(new MeldStats(540, 306, 192), result.After);
    }

    [Fact]
    public void Reaching_a_known_recipe_minimum_beats_a_higher_general_score()
    {
        var gear = new MeldPiece(0, 301, 3, false, 100, 1, false, new(1, 1, 0), []);
        MeldMateria[] choices = [Materia(1, 0, 1), Materia(2, 1, 1)];
        MeldGoal[] goals = [new(200, 50, 1, new(101, 100, 0)), new(201, 50, 2, new(103, 100, 0))];
        var plan = MeldPlanner.Build(8, new(100, 100, 20), [gear], choices, default, goals: goals);
        Assert.Equal(200u, plan.Goal?.ItemId);
        Assert.Equal(new MeldStats(101, 100, 20), plan.After);
        var custom = MeldPlanner.Build(8, new(100, 100, 20), [gear], choices, new(100, 101, 0), goals: goals);
        Assert.Equal(new MeldStats(100, 101, 20), custom.After);
    }

    [Fact]
    public void Conflicting_quality_and_materia_do_not_identify_the_physical_copy()
    {
        var saved = new GearCopy(300, true, [21], [10], Slot: 12);
        var copies = new[] { saved with { Hq = false, Location = 5 }, saved with { Grades = [11], Location = 6 } };
        Assert.Equal(-1, GearMatcher.Match([saved], copies).Single().Location);
        Assert.Equal(-1, GearMatcher.Match([saved], [copies[0] with { Grades = [1] }]).Single().Location);
    }

    [Fact]
    public void A_limited_search_returns_a_wearable_plan_and_marks_it_as_provisional()
    {
        var a = new MeldPiece(0, 101, 0, true, 100, 1, false, new(10, 10, 0), []);
        var b = a with { Slot = 1, ItemId = 102, Location = 1 };
        MeldMateria[] choices = [Materia(1, 0, 10), Materia(2, 1, 10)];
        var limited = MeldPlanner.Build(8, default, [a, b], choices, new(15, 10, 0), searchBudget: 1);
        Assert.False(limited.Complete);
        Assert.All(limited.Items, p => Assert.Single(p.Melds));
        var complete = MeldPlanner.Build(8, default, [a, b], choices, new(15, 10, 0));
        Assert.True(complete.Complete);
        Assert.Equal(new MeldStats(10, 10, 0), complete.After);
    }

    [Fact]
    public void Indistinguishable_rings_warn_about_the_other_jobs_actual_stat_loss()
    {
        var ring = new MeldPiece(11, 301, 40, true, 100, 1, false, new(20, 20, 15), [2]);
        var otherCopy = ring with { Location = 41, Slot = 12, Room = new(9, 12, 5) };
        Assert.True(ring.MayBeSameCopy(otherCopy));
        Assert.False(ring.MayBeSameCopy(otherCopy with { Current = [3] }));
        var replace = new ItemMeldPlan(ring, [1], new(12, -20, 0), 0);
        Assert.Equal(new MeldStats(9, -12, 0), replace.GainOn(otherCopy, [Materia(1, 0, 12), Materia(2, 1, 20)]));
    }

    [Fact]
    public void A_worn_job_without_a_saved_set_can_plan_melds_without_becoming_a_run_gearset()
    {
        var job = new JobStats { ClassJobId = 18, WornGear = true, UnsavedMeldBaseline = new(new(100, 200, 300), StatSource.Measured) };
        Assert.Equal(0, job.GearsetNumber);
        Assert.Equal(StatSource.None, job.Source);
        Assert.Equal(new MeldBaseline(new(100, 200, 300), StatSource.Measured), job.BaselineForMelds());
        var saved = new JobStats { GearsetNumber = 2, Stats = [120, 180, 310], Source = StatSource.GearOnly };
        Assert.Equal(new MeldBaseline(new(120, 180, 310), StatSource.GearOnly), saved.BaselineForMelds());
    }

    [Fact]
    public void A_recipe_can_need_a_mix_of_stats_absent_from_every_single_stat_maximum()
    {
        var a = new MeldPiece(0, 101, 0, true, 100, 1, false, new(1, 1, 1), []);
        var b = a with { Slot = 1, ItemId = 102, Location = 1 };
        var goal = new MeldGoal(200, 50, 1, new(101, 101, 0));
        MeldMateria[] choices = [Materia(1, 0, 1), Materia(2, 1, 1), Materia(3, 2, 1)];
        var result = MeldPlanner.Build(8, new(100, 100, 20), [a, b], choices, default, goals: [goal]);
        Assert.Equal(goal, result.Goal);
        Assert.Equal(new MeldStats(101, 101, 20), result.After);
    }

    [Fact]
    public void An_explicit_target_wins_when_an_automatic_minimum_needs_the_same_slot()
    {
        var gear = new MeldPiece(0, 301, 3, false, 100, 1, false, new(1, 1, 0), []);
        var plan = MeldPlanner.Build(8, new(100, 100, 20), [gear], [Materia(1, 0, 1), Materia(2, 1, 1)],
            new(101, 0, 0), goals: [new(200, 50, 1, new(0, 101, 0))]);
        Assert.Equal(new MeldStats(101, 100, 20), plan.After);
    }

    [Fact]
    public void The_shared_set_combines_losses_and_accounts_for_an_indistinguishable_spare_ring()
    {
        var ring = new MeldPiece(11, 301, 40, true, 100, 1, false, new(20, 20, 15), [2], Copies: 2);
        var other = ring with { Slot = 4, ItemId = 306, Location = 44, Copies = 1 };
        var plan = new MeldPlan(default, [new(ring, [1], default, 0), new(other, [1], default, 0)], default, null, true);
        MeldMateria[] options = [Materia(1, 0, 4), Materia(2, 1, 6)];
        var range = plan.SharedChange([ring, other], options);
        Assert.Equal(-12, range.Low.Secondary);
        Assert.Equal(-6, range.High.Secondary);
        var bothRings = plan.SharedChange([ring, ring with { Slot = 12, Location = 41 }, other], options);
        Assert.Equal(-12, bothRings.High.Secondary);
    }

    [Theory]
    [InlineData(8u, 1u)]
    [InlineData(16u, 3u)]
    [InlineData(17u, 3u)]
    [InlineData(18u, 2u)]
    public void Automatic_priorities_depend_on_the_job(uint job, uint expected)
    {
        var piece = new MeldPiece(0, 100, 0, true, 100, 1, false, new(50, 50, 50), []);
        MeldMateria[] choices = [Materia(1, 1, 14), Materia(2, 0, 20), Materia(3, 2, 6)];
        Assert.Equal(expected, Assert.Single(MeldPlanner.Build(job, default, [piece], choices, default).Items).Melds.Single());
    }

    [Fact]
    public void A_capped_piece_keeps_its_original_prefix_including_an_unrelated_meld()
    {
        var piece = new MeldPiece(3, 101, 0, true, 100, 2, false, new(4, 0, 0), [99, 1]);
        var plan = MeldPlanner.Build(8, new(104, 20, 30), [piece], [Materia(1, 0, 5), Materia(2, 0, 15)], default);
        var item = Assert.Single(plan.Items);
        Assert.Equal(2, item.Kept);
        Assert.Equal(0, item.Added);
        Assert.Equal(new MeldStats(104, 20, 30), plan.After);
    }

    [Fact]
    public void A_grade_with_the_same_capped_gain_fills_a_guaranteed_slot_without_adding_overmelds()
    {
        var piece = new MeldPiece(3, 101, 0, false, 100, 1, false, new(4, 0, 0), []);
        var plan = MeldPlanner.Build(8, new(100, 0, 0), [piece], [Materia(1, 0, 5), Materia(2, 0, 15)], new(120, 0, 0));
        Assert.Equal(104, plan.After.Primary);
        Assert.Equal(new uint[] { 1 }, plan.Items.Single().Melds);
    }

    [Fact]
    public void A_saved_piece_is_uncertain_when_two_different_physical_copies_could_be_the_changed_item()
    {
        var saved = new GearCopy(301, true, [21], [1], Slot: 11);
        var result = GearMatcher.Match([saved], [saved with { Grades = [2], Location = 1 }, saved with { Grades = [3], Location = 2 }]);
        Assert.Equal(-1, result.Single().Location);
        Assert.Equal(-1, GearMatcher.Match([saved], []).Single().Location);
    }

    [Fact]
    public void Matching_reserves_the_exact_graded_ring_before_falling_back_for_the_other_finger()
    {
        var low = new GearCopy(300, true, [21], [1], 40);
        var high = new GearCopy(300, true, [21], [5], 41);
        var saved = new[] { new GearCopy(300, true, [21], [3], Slot: 11), high with { Location = -1, Slot = 12 } };
        var result = GearMatcher.Match(saved, [low, high]);

        Assert.Equal(new[] { 40, 41 }, result.Select(p => p.Location));
        Assert.Equal(new[] { 11, 12 }, result.Select(p => p.Slot));
    }

    [Fact]
    public void A_custom_target_leaves_the_flexible_piece_free_for_the_larger_gain()
    {
        var flexible = new MeldPiece(3, 101, 1, false, 100, 1, false, new(12, 10, 0), []);
        var other = new MeldPiece(4, 102, 2, false, 100, 1, false, new(12, 3, 0), []);
        MeldMateria[] materia = [Materia(1, 0, 12), Materia(2, 1, 10)];
        var plan = MeldPlanner.Build(8, new(100, 100, 20), [flexible, other], materia, new(124, 0, 0));

        Assert.Equal(new MeldStats(124, 100, 20), plan.After);
        var partial = MeldPlanner.Build(8, new(100, 100, 20), [flexible, other], materia, new(112, 0, 0));
        Assert.Equal(new MeldStats(112, 110, 20), partial.After);
    }

    [Fact]
    public void Plans_the_whole_item_including_replacements_and_only_legal_advanced_slots()
    {
        var gear = new MeldPiece(0, 101, 7, true, 100, 1, true, new(100, 0, 0), [1]);
        MeldMateria[] choices = [Materia(1, 0, 1), Materia(2, 0, 10, firstOnly: true), Materia(3, 0, 6), Materia(4, 0, 99, 101)];
        var plan = MeldPlanner.Build(8, new(51, 20, 30), [gear], choices, default);

        Assert.Equal(new MeldStats(88, 20, 30), plan.After);
        Assert.Equal(new uint[] { 2, 2, 3, 3, 3 }, Assert.Single(plan.Items).Melds);
    }

    [Fact]
    public void Landed_advanced_melds_stay_unless_a_target_needs_their_slots()
    {
        // Five Craftsmanship melds, four of them advanced. Swapping all five to Control scores +10 by the weights, but
        // would throw away four landed advanced melds and cost dozens of materia to land them again.
        MeldMateria[] materia = [new(1, 0, 20, 1, [10, 5, 5, 5], [10, 5, 5, 5]), new(2, 1, 11, 1, [10, 5, 5, 5], [10, 5, 5, 5])];
        var piece = new MeldPiece(0, 100, 0, true, 700, 1, true, new(100, 100, 100), [1, 1, 1, 1, 1]);
        var before = new MeldStats(1000, 1000, 500);

        var free = MeldPlanner.Build(8, before, [piece], materia, default);
        Assert.Equal(0, free.Items[0].Removed);

        var needed = MeldPlanner.Build(8, before, [piece], materia, new(0, 1050, 0));
        Assert.True(needed.After.Secondary >= 1050);
    }

    private static MeldMateria Rated(uint id, int stat, int value) => new(id, stat, value, 1, [10, 5, 5, 5], [10, 5, 5, 5]);

    [Fact]
    public void A_junk_landed_advanced_meld_is_replaced_when_the_gain_is_large()
    {
        // Slot 2 holds a low-grade +6 that landed at 10%; a +20 there is worth the expected 9 materia to land it again.
        MeldMateria[] materia = [Rated(1, 0, 20), Rated(9, 0, 6)];
        var piece = new MeldPiece(0, 100, 0, true, 700, 1, true, new(100, 100, 100), [1, 9]);

        var plan = MeldPlanner.Build(8, new MeldStats(1000, 1000, 500), [piece], materia, default);

        Assert.Equal(1u, plan.Items[0].Melds[1]);
    }

    [Fact]
    public void A_landed_advanced_meld_on_a_capped_stat_is_replaced()
    {
        // Craftsmanship has room for one +20 only: the landed second one adds nothing.
        MeldMateria[] materia = [Rated(1, 0, 20), Rated(2, 1, 11)];
        var piece = new MeldPiece(0, 100, 0, true, 700, 1, true, new(20, 100, 100), [1, 1]);

        var plan = MeldPlanner.Build(8, new MeldStats(1000, 1000, 500), [piece], materia, default);

        Assert.Equal(2u, plan.Items[0].Melds[1]);
    }

    [Fact]
    public void Four_new_risky_melds_for_one_point_lose_to_keeping()
    {
        // Slot 2's +19 could become +20, but only by removing and landing slots 2 to 5 again.
        MeldMateria[] materia = [Rated(1, 0, 20), Rated(9, 0, 19)];
        var piece = new MeldPiece(0, 100, 0, true, 700, 1, true, new(200, 100, 100), [1, 9, 1, 1, 1]);

        var plan = MeldPlanner.Build(8, new MeldStats(1000, 1000, 500), [piece], materia, default);

        Assert.Equal(0, plan.Items[0].Removed);
    }
}
