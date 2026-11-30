using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public class CosmicExpeditionGoalTests
{
    [Theory]
    [InlineData(MissionKind.None, MissionKind.None, true)]
    [InlineData(MissionKind.Master, MissionKind.Master, true)]
    [InlineData(MissionKind.Chained | MissionKind.Weather, MissionKind.Chained, false)]
    [InlineData(MissionKind.Time, MissionKind.Weather | MissionKind.Time, true)]
    [InlineData(MissionKind.TwoClass, MissionKind.Master, false)]
    [InlineData(MissionKind.Critical, MissionKind.Critical, false)]
    public void The_plan_and_live_board_agree_on_optional_missions(MissionKind mission, MissionKind enabled, bool eligible)
        => Assert.Equal(eligible, CosmicGoals.BoardAllows(mission, enabled));

    [Theory]
    [InlineData(1, 3, 10, 10, 10, 1)]
    [InlineData(6, 3, 10, 20, 20, 6)]
    [InlineData(7, 3, 10, 20, 30, 6)]
    [InlineData(7, 3, 10, 9, 30, 0)]
    [InlineData(1200, 10, 20, 5000, 2400, 990)]
    [InlineData(0, 1, 2, 20, 0, 0)]
    public void Shopping_uses_whole_exchange_bundles(int requested, int units, int price, int budget, long cost, int possible)
    {
        Assert.Equal(cost, Core.Logic.Run.ExchangeBalance.CostFor(requested, units, price));
        Assert.Equal(possible, Core.Logic.Run.ExchangeBalance.Affordable(requested, units, price, budget));
    }

    [Theory]
    [InlineData(9, 90, false, false)]
    [InlineData(10, 90, true, false)]
    [InlineData(89, 90, true, false)]
    [InlineData(90, 90, false, true)]
    [InlineData(100, 120, false, true)]
    public void Levels_stop_each_class_at_its_target(int level, int target, bool selectable, bool done)
    {
        var entry = CosmicGoals.Level(16, 50, level, target);
        Assert.Equal(done, entry.Done);
        Assert.Equal(selectable, CosmicTools.Next(new[] { entry }) != null);
    }

    [Fact]
    public void A_capped_class_yields_to_the_next_selected_class()
    {
        var ready = CosmicGoals.Level(16, 100, 90, 90);
        var next = CosmicGoals.Level(17, 50, 80, 90);
        Assert.Equal(next, CosmicTools.Next(new[] { ready, next }));
    }

    [Theory]
    [InlineData(10, Tier.Bronze, 115)]
    [InlineData(49, Tier.Gold, 115)]
    [InlineData(50, Tier.Silver, 10)]
    [InlineData(89, Tier.Gold, 10)]
    [InlineData(90, Tier.Bronze, 5)]
    [InlineData(99, Tier.None, 0)]
    [InlineData(100, Tier.Gold, 0)]
    public void Levelling_compares_the_modifier_for_the_current_class_level(int level, Tier tier, int expected)
        => Assert.Equal(expected, CosmicGoals.ExperienceWeight(new[] { 115, 10, 5 }, level, tier));

    [Theory]
    [InlineData(Planet.SinusArdorum, 0)]
    [InlineData(Planet.Phaenna, 47594)]
    [InlineData(Planet.Oizys, 49802)]
    [InlineData(Planet.Auxesia, 52092)]
    public void An_exploration_token_pays_only_on_its_own_planet(Planet planet, uint token)
        => Assert.Equal(token, planet.ExplorationToken());

    [Fact]
    public void A_mission_only_pays_the_named_token_for_a_successful_tier()
    {
        var reward = new MissionReward(200, 190, 0, 47594, 2);
        Assert.Equal(0, CosmicGoals.TokenYield(reward, 49802, Tier.Gold));
        Assert.Equal(0, CosmicGoals.TokenYield(reward, 47594, Tier.None));
        Assert.Equal(2, CosmicGoals.TokenYield(reward, 47594, Tier.Gold));
        Assert.Equal(2, CosmicGoals.TokenYield(reward, 47594, Tier.Bronze));
    }
}
