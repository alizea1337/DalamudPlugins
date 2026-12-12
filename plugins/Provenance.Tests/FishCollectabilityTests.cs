using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Scrips;
using Xunit;

namespace Provenance.Tests;

public class FishCollectabilityTests
{
    [Fact]
    public void An_unknown_question_warns_once_even_if_the_window_was_slow_to_load()
    {
        var wait = new CollectablePromptWait();
        var start = DateTime.UnixEpoch;
        Assert.Equal((false, false), wait.Observe(start, null));
        Assert.Equal((true, false), wait.Observe(start.AddSeconds(3), false));
        Assert.Equal((false, false), wait.Observe(start.AddSeconds(4), false));
        Assert.Equal((false, true), wait.Observe(start.AddSeconds(16), false));
        wait.Reset();
        Assert.Equal((false, false), wait.Observe(start.AddSeconds(20), true));
        Assert.Equal((true, false), wait.Observe(start.AddSeconds(21), false));
    }

    [Theory]
    [InlineData("Preserve with 310?", 311, false)]
    [InlineData("Preserve with 311?", 311, true)]
    [InlineData("Preserve with 500?", 311, true)]
    [InlineData("Preserve with 1,000?", 1000, true)]
    [InlineData("Preserve with 1.000?", 1001, false)]
    [InlineData("Preserve with 1\u202f234?", 1234, true)]
    [InlineData("Preserve with 1\u00a0234?", 1235, false)]
    [InlineData("Preserve with 1000?", 1000, true)]
    [InlineData("Preserve with 1,00?", 100, null)]
    [InlineData("Preserve with 1 00?", 100, null)]
    [InlineData("Preserve with 1  00?", 100, null)]
    [InlineData("Preserve with 1, 000?", 100, null)]
    [InlineData("Preserve with 1..000?", 100, null)]
    [InlineData("Preserve with 1,0.00?", 100, null)]
    [InlineData("Preserve with 1,000.5?", 100, null)]
    [InlineData("Preserve with no value?", 311, null)]
    [InlineData("Another prompt: Preserve with 100?", 311, null)]
    [InlineData("Preserve with 300? Discard it?", 311, null)]
    public void The_rendered_game_question_decides_whether_to_keep_a_catch(string text, int minimum, bool? expected)
        => Assert.Equal(expected, new FishCollectability("Preserve with ", "?").Keep(text, minimum));

    [Fact]
    public void Scrip_bags_can_update_one_look_before_the_landing()
    {
        var watch = new PlainCatchWatch();
        watch.Watch(42, 0, 0, 0);
        PlainCatchStep Catch(int total)
        {
            watch.Observe(42, 0, total, 1);
            watch.Landed(42, 1);
            var step = watch.Observe(42, 0, total, 1).Step;
            for (int i = 0; i < PlainCatchWatch.LandingLooks; i++) watch.Observe(42, 0, total, 1);
            return step;
        }
        // The first catch pays, only the following ones count towards the limit.
        for (int i = 1; i <= PlainCatchWatch.ScripLimit; i++) Assert.Equal(PlainCatchStep.None, Catch(i));
        Assert.Equal(PlainCatchStep.GiveUp, Catch(PlainCatchWatch.ScripLimit + 1));
    }

    [Fact]
    public void Repeated_unpaid_fish_are_bounded_but_a_paying_catch_resets_the_count()
    {
        var watch = new PlainCatchWatch();
        watch.Watch(42, 0, 0, paying: 0);
        int plain = 0, total = 0, paying = 0;
        PlainCatchStep Catch(bool normal, bool qualifies)
        {
            watch.Landed(42, 1);
            if (normal) plain++; else total++;
            if (qualifies) paying++;
            var first = watch.Observe(42, plain, total, paying);
            var next = watch.Observe(42, plain, total, paying);
            return normal ? next.Step : first.Step;
        }
        for (int i = 1; i < PlainCatchWatch.ScripLimit; i++) Assert.Equal(PlainCatchStep.None, Catch(true, false));
        Assert.Equal(PlainCatchStep.None, Catch(false, true));
        for (int i = 1; i < PlainCatchWatch.ScripLimit; i++) Assert.Equal(PlainCatchStep.None, Catch(false, false));
        Assert.Equal(PlainCatchStep.GiveUp, Catch(true, false));
        Assert.True(watch.GaveUp(42));
        Assert.False(watch.GaveUp(43));
    }

    [Fact]
    public void Only_decline_when_every_possible_collectable_at_the_spot_falls_short()
    {
        var question = new FishCollectability("Preserve with ", "?");
        var minimum = FishCollectability.SpotMinimum([310, 490]);
        Assert.False(question.Keep("Preserve with 309?", minimum));
        Assert.True(question.Keep("Preserve with 310?", minimum));
        Assert.Equal(0, FishCollectability.SpotMinimum([310, 0])); // ordinary collectable by-catch
        Assert.Equal(0, FishCollectability.SpotMinimum([]));
        Assert.Equal(0, FishCollectability.SpotMinimum([310, -1]));
    }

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
