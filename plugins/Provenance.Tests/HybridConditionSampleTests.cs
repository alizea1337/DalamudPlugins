using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public class HybridConditionSampleTests
{
    [Theory]
    [InlineData(62)]
    [InlineData(63)]
    [InlineData(100)]
    public void Ordinary_crafts_follow_the_existing_level_and_forced_transition_model(int level)
    {
        Assert.True(CraftForecastConditions.Supports(15));
        foreach (var current in new[] { CraftCondition.Normal, CraftCondition.Good, CraftCondition.Excellent, CraftCondition.Poor })
            for (var i = 0; i < 100; i++)
                Assert.Equal(CraftConditions.Next(current, i / 100d, level),
                    CraftForecastConditions.Next(15, current, level, i / 100d));
    }

    [Theory]
    [InlineData(1523, 20, 12, 15, 8, 15, 10, 10, 0, 10)]
    [InlineData(995, 32, 4, 0, 15, 10, 12, 15, 12, 0)]
    [InlineData(1011, 22, 12, 12, 12, 10, 10, 12, 10, 0)]
    [InlineData(1459, 32, 12, 15, 10, 0, 12, 14, 0, 5)]
    public void The_estimates_match_the_measured_sets_for_aqueduct_captain_marble_and_wood(int mask, int normal, int good,
        int centered, int sturdy, int pliant, int malleable, int primed, int omen, int robust)
    {
        var expected = new[] { normal, good, 0, 0, centered, sturdy, pliant, malleable, primed, omen, robust };
        Assert.Equal(expected, Counts(mask, CraftCondition.Normal));
        // Unlike ordinary recipes, an expert recipe can roll Good straight after Good.
        Assert.Equal(expected, Counts(mask, CraftCondition.Good));
    }

    [Theory]
    [InlineData(19, 48, 12)]
    [InlineData(35, 48, 12)]
    [InlineData(67, 48, 12)]
    [InlineData(115, 46, 12)]
    [InlineData(131, 48, 12)]
    [InlineData(243, 30, 12)]
    [InlineData(259, 48, 12)]
    [InlineData(435, 40, 12)]
    [InlineData(483, 37, 12)]
    [InlineData(499, 30, 12)]
    [InlineData(515, 68, 2)]
    [InlineData(627, 42, 4)]
    [InlineData(1363, 45, 12)]
    [InlineData(1491, 25, 17)]
    public void Other_measured_expert_sets_draw_only_their_own_random_conditions(int mask, int normal, int good)
    {
        var counts = Counts(mask, CraftCondition.Normal);
        Assert.Equal(normal, counts[(int)CraftCondition.Normal]);
        Assert.Equal(good, counts[(int)CraftCondition.Good]);
        var seen = 0;
        for (var i = 0; i < counts.Length; i++)
            if (counts[i] > 0) seen |= 1 << i;
        Assert.Equal(mask, seen);
    }

    // Sample one midpoint per percentage point. This checks every interval without random tolerances.
    private static int[] Counts(int mask, CraftCondition current)
    {
        Assert.True(CraftForecastConditions.Supports(mask));
        var counts = new int[Enum.GetValues<CraftCondition>().Length];
        for (var i = 0; i < 100; i++)
            counts[(int)CraftForecastConditions.Next(mask, current, 100, (i + 0.5) / 100)]++;
        return counts;
    }

    [Theory]
    [InlineData(1011, CraftCondition.GoodOmen, CraftCondition.Good)]
    [InlineData(1523, CraftCondition.Robust, CraftCondition.Sturdy)]
    [InlineData(1363, CraftCondition.Robust, CraftCondition.Sturdy)]
    public void A_forced_successor_can_be_absent_from_the_random_set(int mask, CraftCondition current, CraftCondition forced)
    {
        Assert.Equal(forced, CraftForecastConditions.Next(mask, current, 100, 0));
        Assert.Equal(forced, CraftForecastConditions.Next(mask, current, 100, 0.99));
        Assert.Equal(forced, CraftForecastConditions.Next(mask, current, 100, Math.BitDecrement(1.0)));
        Assert.Equal(Counts(mask, CraftCondition.Normal), Counts(mask, forced));
    }

    [Theory]
    [InlineData(-0.2)]
    [InlineData(1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Invalid_rolls_cannot_leak_through_a_forced_condition(double roll)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CraftForecastConditions.Next(15, CraftCondition.Good, 100, roll));
        Assert.Throws<ArgumentOutOfRangeException>(() => CraftForecastConditions.Next(1523, CraftCondition.Robust, 100, roll));
    }

    [Fact]
    public void The_source_must_be_possible_on_the_recipe_or_left_by_Miracle()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CraftForecastConditions.Next(15, CraftCondition.GoodOmen, 100, 0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => CraftForecastConditions.Next(1523, CraftCondition.Excellent, 100, 0.1));
        Assert.Equal(Counts(15, CraftCondition.Normal), Counts(15, CraftCondition.Pliant));
    }

    [Fact]
    public void An_unknown_current_condition_has_no_transition()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CraftForecastConditions.Next(15, (CraftCondition)42, 100, 0.8));
        Assert.Throws<ArgumentOutOfRangeException>(() => CraftForecastConditions.Next(995, (CraftCondition)(-1), 100, 0.8));
    }

    [Theory]
    [InlineData(15, CraftCondition.Good)]
    [InlineData(995, CraftCondition.GoodOmen)]
    [InlineData(1523, CraftCondition.Robust)]
    public void Miracle_rerolls_the_opening_then_draws_six_equal_outcomes_even_outside_the_recipe_mask(int mask, CraftCondition before)
    {
        var counts = new int[Enum.GetValues<CraftCondition>().Length];
        for (var i = 0; i < 600; i++)
        {
            var roll = (i + 0.5) / 600;
            var opening = CraftForecastConditions.Next(mask, before, 100, roll, miracle: true);
            counts[(int)opening]++;
            Assert.Equal(opening, CraftForecastConditions.Next(mask, CraftCondition.Good, 100, roll, miracle: true));
        }
        Assert.Equal(new[] { 0, 100, 0, 0, 100, 100, 100, 100, 100, 0, 0 }, counts);
        Assert.Equal(Counts(mask, CraftCondition.Normal), Counts(mask, CraftCondition.Centered));
    }

    [Fact]
    public void A_Miracle_does_not_make_an_unknown_set_supported()
        => Assert.Throws<ArgumentOutOfRangeException>(() => CraftForecastConditions.Next(3, CraftCondition.Normal, 100, 0.99,
            miracle: true));

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(2049)]
    public void An_unmeasured_set_never_silently_gets_the_ordinary_odds(int mask)
    {
        Assert.False(CraftForecastConditions.Supports(mask));
        Assert.Throws<ArgumentOutOfRangeException>(() => CraftForecastConditions.Next(mask, CraftCondition.Normal, 100, 0.1));
    }
}
