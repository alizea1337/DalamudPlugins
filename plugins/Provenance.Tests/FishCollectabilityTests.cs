using System.Collections.Generic;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Scrips;
using Xunit;

namespace Provenance.Tests;

public class FishCollectabilityTests
{
    [Theory]
    [InlineData("Preserve with 310?", 311, false)]
    [InlineData("Preserve with 311?", 311, true)]
    [InlineData("Preserve with 500?", 311, true)]
    [InlineData("Preserve with no value?", 311, null)]
    [InlineData("Another prompt: Preserve with 100?", 311, null)]
    [InlineData("Preserve with 300? Discard it?", 311, null)]
    public void The_rendered_game_question_decides_whether_to_keep_a_catch(string text, int minimum, bool? expected)
        => Assert.Equal(expected, new FishCollectability("Preserve with ", "?").Keep(text, minimum));

    [Fact]
    public void Ordinary_collectable_sessions_keep_the_recognised_question_without_reading_a_rating()
    {
        Assert.True(FishCollectability.OrdinaryQuestion("Preserve the following item", "Preserve the following item with an unknown rating?"));
        Assert.False(FishCollectability.OrdinaryQuestion("", "Another question?"));
        Assert.False(FishCollectability.OrdinaryQuestion("Preserve the following item", "Discard this item?"));
    }

    [Fact]
    public void A_game_question_can_end_with_the_rating()
        => Assert.False(new FishCollectability("Collectability: ", "").Keep("Collectability: 40", 41));

    [Fact]
    public void A_fishing_round_plans_only_the_catches_still_needed_and_counts_paying_fish()
    {
        const uint currency = 33913;
        var trout = FakeCatalog.Trout;
        var option = new CollectableOption(trout, 18, 60, currency, 10, 15, 20, 49, 64, 80, 2, false);
        var task = ScripPlanner.Plan(currency, 30, [option], _ => 60, inBags: _ => [48, 49])!;
        var plan = ScripPlanner.PlanRound([task], new FakeCatalog(),
            new Dictionary<uint, int>(), new PlannerOptions());
        Assert.Equal(1, task.Held);
        Assert.Equal(Supply.Fish, plan[trout]!.Supply);
        Assert.Equal(2, plan[trout]!.Remaining);
    }

    [Fact]
    public void The_value_can_be_inside_a_localised_multiline_prompt()
    {
        var question = new FishCollectability("Diesen Fang als Sammlerstück einholen?\nSammlerwert: ", "\n\nSammlerstücke können nicht weitergegeben oder verkauft werden.");
        Assert.False(question.Keep("Diesen Fang als Sammlerstück einholen?\r\nSammlerwert: 48\n\nSammlerstücke können nicht weitergegeben oder verkauft werden.", 49));
    }
}
