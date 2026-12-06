using System;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public class CraftConsumableTests
{
    private static readonly DateTime Start = new(2026, 12, 6, 23, 17, 43, DateTimeKind.Utc);
    private static readonly ConsumableInfo Meal = new(46253, "All i Pebre", 0, ConsumableKind.Food,
        Discipline.Hand, 750, true, [], 694, 694);

    [Fact]
    public void Rejected_food_must_be_retried_and_observed_before_preparation_can_advance()
    {
        var serving = new CraftConsumable(Meal, true, Start);
        Assert.Equal(ServingAction.Use, serving.Next(Start, 0, 90, 49, ready: true));
        serving.Submitted(Start, 49, accepted: false);
        Assert.Equal(ServingAction.Wait, serving.Next(Start.AddSeconds(0.3), 0, 90, 49, ready: true));
        Assert.Equal(ServingAction.Use, serving.Next(Start.AddSeconds(2), 0, 90, 49, ready: true));
        serving.Submitted(Start.AddSeconds(2), 49, accepted: true);
        Assert.Equal(ServingAction.Wait, serving.Next(Start.AddSeconds(3), 0, 90, 49, ready: true));
        Assert.Equal(ServingAction.Active, serving.Next(Start.AddSeconds(4), 1798, 90, 48, ready: true));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(49, 48)]
    public void A_serving_that_left_the_bags_waits_for_confirmation_without_using_another(int before, int after)
    {
        var serving = new CraftConsumable(Meal, true, Start);
        serving.Submitted(Start, before, accepted: true);
        Assert.Equal(ServingAction.Wait, serving.Next(Start.AddSeconds(6), 0, 90, after, ready: true));
        Assert.Equal(ServingAction.Wait, serving.Next(Start.AddSeconds(8), 0, 90, before, ready: true));
        Assert.Equal(ServingAction.Active, serving.Next(Start.AddSeconds(9), 1798, 90, after, ready: false));
    }

    [Fact]
    public void The_last_serving_can_still_be_active_with_an_empty_bag()
    {
        var serving = new CraftConsumable(Meal, true, Start);
        Assert.Equal(ServingAction.Missing, serving.Next(Start, 0, 90, 0, ready: true));
        Assert.Equal(ServingAction.Active, serving.Next(Start, 1798, 90, 0, ready: false));
    }

    [Fact]
    public void The_selected_food_or_medicine_must_match_its_effect_and_quality()
    {
        var medicine = Meal with { Kind = ConsumableKind.Medicine, ItemFood = 651, ItemFoodHq = 651 };
        Assert.True(Meal.MatchesEffect(10694, requireHq: true));
        Assert.False(Meal.MatchesEffect(694, requireHq: true));
        Assert.False(Meal.MatchesEffect(10651, requireHq: false));
        Assert.True(Meal.MatchesEffect(10694, requireHq: false));
        Assert.True(Meal.MatchesEffect(694, requireHq: false));
        Assert.True(medicine.MatchesEffect(10651, requireHq: true));
        Assert.False(medicine.MatchesEffect(10694, requireHq: true));
        var differentHqRow = Meal with { ItemFoodHq = 700 };
        Assert.True(differentHqRow.MatchesEffect(10700, requireHq: true));
        Assert.False(differentHqRow.MatchesEffect(10694, requireHq: true));
    }

    [Theory]
    [InlineData(true, 4, 1, true, 1)]
    [InlineData(true, 4, 0, false, 4)]
    [InlineData(false, 4, 1, false, 4)]
    [InlineData(false, 0, 1, false, 0)]
    public void Stock_respects_the_HQ_preference_and_normal_quality_fallback(bool preferHq, int normal, int high, bool expectedHq, int count)
        => Assert.Equal((expectedHq, count), CraftConsumable.StockFor(preferHq, normal, high));

    [Fact]
    public void A_permanent_lock_or_missing_reply_stops_before_a_dependent_craft()
    {
        var serving = new CraftConsumable(Meal, true, Start);
        Assert.Equal(ServingAction.Wait, serving.Next(Start, 0, 90, 49, ready: false));
        Assert.Equal(ServingAction.Failed, serving.Next(Start.AddMinutes(1), 0, 90, 49, ready: false));
        var lost = new CraftConsumable(Meal, true, Start);
        for (var n = 0; n < 3; n++)
        {
            var now = Start.AddSeconds(n * 6);
            Assert.Equal(ServingAction.Use, lost.Next(now, 0, 90, 49, ready: true));
            lost.Submitted(now, 49, accepted: true);
        }
        Assert.Equal(ServingAction.Wait, lost.Next(Start.AddSeconds(13), 0, 90, 49, ready: true));
        Assert.Equal(ServingAction.Failed, lost.Next(Start.AddSeconds(18), 0, 90, 49, ready: true));
    }

    [Fact]
    public void A_late_accepted_use_gets_time_to_settle_even_if_the_character_was_busy_for_most_of_the_wait()
    {
        var serving = new CraftConsumable(Meal, true, Start);
        Assert.Equal(ServingAction.Use, serving.Next(Start.AddSeconds(29), 0, 90, 1, ready: true));
        serving.Submitted(Start.AddSeconds(29), 1, accepted: true);
        Assert.Equal(ServingAction.Wait, serving.Next(Start.AddSeconds(31), 0, 90, 0, ready: false));
        Assert.Equal(ServingAction.Active, serving.Next(Start.AddSeconds(33), 1798, 90, 0, ready: false));
        Assert.Equal(ServingAction.Failed, serving.Next(Start.AddSeconds(35), 0, 90, 0, ready: false));
    }
}
