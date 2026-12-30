using System;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public class ExpertReplayTests
{
    // One fixed block per setup. These lower bounds catch regressions in the solver and
    // are not success rates for other rolls. Every abandoned attempt counts against them.
    [Theory]
    [InlineData(1523, 60, 11250, 31520, 31500, 110, 960)] // Aqueduct
    [InlineData(1523, 60, 11250, 31520, 31500, 65, 800)]
    [InlineData(1011, 40, 8900, 23000, 23000, 110, 991)] // Reinforcement Supplies III
    [InlineData(1011, 40, 8900, 23000, 23000, 50, 850)]
    [InlineData(1011, 65, 12000, 32300, 32300, 110, 980)] // Planetary Marble Resin
    [InlineData(1459, 35, 7500, 21000, 21000, 110, 960)] // Oizys Essentials
    [InlineData(1459, 35, 7500, 21000, 21000, 44, 900)]
    public void Meet_the_delivery_floor_and_stay_inside_the_clock(int mask, int durability, int progress,
        int quality, int floor, int budget, int minimum)
    {
        var settings = new SimSettings(791, durability, progress, quality, 332, 346, 100)
            { RequiredGain = floor, EnhancedGood = true };
        var (made, _) = Replay(settings, mask, budget);
        Assert.InRange(made, minimum, Trials);
    }

    [Theory]
    [InlineData(1523, 676, 60, 7800, 25100, 331, 338, 49, 840)] // Survey Crew Suit
    [InlineData(995, 676, 45, 6900, 22100, 315, 299, 75, 750)] // Captain's Survey Suit
    [InlineData(1459, 791, 50, 9800, 27900, 332, 346, 110, 525)] // Oizys Scrap Wood
    public void Improve_optional_quality_without_losing_the_progress_route(int mask, int cp, int durability,
        int progress, int quality, int baseProgress, int baseQuality, int budget, int minimum)
    {
        var settings = new SimSettings(cp, durability, progress, quality, baseProgress, baseQuality, 100)
            { EnhancedGood = true };
        var (made, capped) = Replay(settings, mask, budget);
        Assert.Equal(Trials, made);
        Assert.InRange(capped, minimum, Trials);
    }

    private const int Trials = 1000;

    private static (int Made, int Capped) Replay(SimSettings s, int mask, int budget)
    {
        Assert.True(ExpertStrategy.CanStart(s, budget));
        int made = 0, capped = 0;
        for (var trial = 0; trial < Trials; trial++)
        {
            var rng = new Random(60190284 + trial);
            var solver = new ExpertStrategy(s, mask);
            var state = SimState.Start(s);
            var condition = CraftCondition.Normal;
            for (var step = 0; !state.IsFinal(s); step++)
            {
                var left = budget - step;
                if (solver.Choose(state, condition, step, left) is not { } action) break;
                Assert.True(left > 0 && step < ExpertStrategy.Limit);
                Assert.True(solver.CanSend(state, action, condition, true, left));
                Assert.False(solver.CanSend(state, action, condition, false, left));
                if (RaphaelSim.TryRisk(state, action, condition, s, out var hit, out var miss))
                    state = rng.Next(100) < RaphaelSim.SuccessRate(state, action, condition) ? hit : miss;
                else
                    Assert.True(RaphaelSim.TryUse(state, action, condition, s, out state));
                if (RaphaelSim.UsesStep(action) && !state.IsFinal(s))
                    condition = CraftForecastConditions.Next(mask, condition, s.JobLevel, rng.NextDouble());
            }
            if (!state.IsFinal(s)) continue;
            Assert.True(state.Progress >= s.MaxProgress && state.Quality >= s.RequiredGain);
            made++;
            if (state.Quality >= s.MaxQuality) capped++;
        }
        return (made, capped);
    }
}
