using Provenance.Core.Logic.Crafting;
using Xunit;
using static Provenance.Core.Logic.Crafting.CraftCondition;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Tests;

public class ExpertOutlookTests
{
    private static readonly SimSettings Settings = new(791, 60, 11250, 31500, 332, 346, 100) { RequiredGain = 31500 };

    [Theory]
    [InlineData(1523)]
    [InlineData(1011)]
    [InlineData(1459)]
    public void Spend_a_Good_on_quality_when_recovering_CP_would_leave_no_way_to_deliver(int mask)
    {
        var s = Settings with { EnhancedGood = true };
        var start = new SimState
        {
            Progress = 11249, Quality = 25143, InnerQuiet = 10, Cp = 42, Durability = 25, Innovation = 1
        };
        // The last turn of Innovation makes Precise worth 2,724, then an
        // unbuffed Good Byregot adds 3,633. Both must land for exactly 31,500.
        var solver = new ExpertStrategy(s, mask);
        Assert.Equal(PreciseTouch, solver.Choose(start, Good, 107, 3));
        Assert.False(solver.CanSend(start, PreciseTouch, Good, false, 3));
        Assert.True(RaphaelSim.TryUse(start, PreciseTouch, Good, s, out var after));
        Assert.Equal(ByregotsBlessing, solver.Choose(after, Good, 108, 2));
        Assert.True(RaphaelSim.TryUse(after, ByregotsBlessing, Good, s, out var ready));
        Assert.Equal(BasicSynthesis, solver.Choose(ready, Normal, 109, 1));
        Assert.Equal(s.RequiredGain, ready.Quality);
        Assert.Equal(0, ready.Cp);
    }

    [Theory]
    [InlineData(1523, ByregotsBlessing)]
    [InlineData(1011, ByregotsBlessing)]
    [InlineData(1459, PreciseTouch)]
    public void Spend_Good_on_Byregot_if_a_discount_can_unlock_a_second_way_to_win(int mask, SimAction first)
    {
        var s = Settings with { EnhancedGood = true };
        var start = new SimState
        {
            Progress = 11249, Quality = 25618, InnerQuiet = 10, Cp = 42, Durability = 25, Innovation = 1
        };
        var solver = new ExpertStrategy(s, mask);
        Assert.Equal(first, solver.Choose(start, Good, 107, 3));
        Assert.False(solver.CanSend(start, first, Good, false, 3));
        Assert.True(RaphaelSim.TryUse(start, first, Good, s, out var after));
        var second = first == PreciseTouch ? ByregotsBlessing : PreciseTouch;
        Assert.Equal(second, solver.Choose(after, Good, 108, 2));
        Assert.True(RaphaelSim.TryUse(after, second, Good, s, out var ready));
        Assert.Equal(BasicSynthesis, solver.Choose(ready, Normal, 109, 1));
        Assert.True(ready.Quality >= s.RequiredGain);
        Assert.Equal(0, ready.Cp);
        if (mask == 1459) return;

        // Both approaches can use a second Good. Only Byregot first leaves
        // enough CP for a Pliant Delicate after a successful free touch.
        Assert.Equal(HastyTouch, solver.Choose(after, Normal, 108, 2));
        Assert.True(RaphaelSim.TryRisk(after, HastyTouch, Normal, s, out var hit, out var miss));
        Assert.Null(solver.Choose(miss, Pliant, 109, 1));
        Assert.Equal(DelicateSynthesis, solver.Choose(hit, Pliant, 109, 1));
        Assert.True(RaphaelSim.TryUse(hit, DelicateSynthesis, Pliant, s, out var end));
        Assert.True(end.Quality >= s.RequiredGain);
        Assert.True(end.Progress >= s.MaxProgress);
    }

    [Fact]
    public void On_the_penultimate_move_a_free_touch_can_still_clear_the_floor()
    {
        var s = Settings with { EnhancedGood = true };
        var at = new SimState
        {
            Progress = 11249, Quality = 30462, InnerQuiet = 10, Cp = 0, Durability = 15
        };
        var policy = new ExpertStrategy(s, 1523);
        Assert.Equal(HastyTouch, policy.Choose(at, Good, 108, 2));
        Assert.True(RaphaelSim.TryRisk(at, HastyTouch, Good, s, out var hit, out var miss));
        Assert.Equal(BasicSynthesis, policy.Choose(hit, Normal, 109, 1));
        Assert.Null(policy.Choose(miss, Normal, 109, 1));
        Assert.False(miss.IsFinal(s));
    }

    [Fact]
    public void Budget_for_quality_on_the_last_synthesis_even_with_just_five_durability()
    {
        var s = Settings with { EnhancedGood = true };
        var at = new SimState
        {
            Progress = 11249, Quality = 28732, InnerQuiet = 10, Cp = 82, Durability = 5
        };
        // One Good Delicate can earn the eight missing units with both buffs.
        var policy = new ExpertStrategy(s, 1523);
        var first = policy.Choose(at, Normal, 107, 3);
        Assert.True(first is GreatStrides or Innovation);
        Assert.True(RaphaelSim.TryUse(at, first.Value, Normal, s, out at));
        var second = first == GreatStrides ? Innovation : GreatStrides;
        Assert.Equal(second, policy.Choose(at, Normal, 108, 2));
        Assert.True(RaphaelSim.TryUse(at, second, Normal, s, out at));
        Assert.Equal(DelicateSynthesis, policy.Choose(at, Good, 109, 1));
        Assert.Null(policy.Choose(at, Normal, 109, 1));
    }

    [Theory]
    [InlineData(31500)]
    [InlineData(0)]
    public void Keep_the_chance_of_a_Pliant_Delicate_after_Byregot(int floor)
    {
        var s = Settings with { RequiredGain = floor };
        var at = new SimState
        {
            Progress = 11249, Quality = 29251, InnerQuiet = 10, Cp = 40, Durability = 15
        };
        var solver = new ExpertStrategy(s, 1523);
        Assert.Equal(ByregotsBlessing, solver.Choose(at, Normal, 108, 2));
        Assert.True(solver.CanSend(at, ByregotsBlessing, Normal, true, 2));
        Assert.True(RaphaelSim.TryUse(at, ByregotsBlessing, Normal, s, out at));
        Assert.Equal(16, at.Cp);
        Assert.Equal(floor == 0 ? BasicSynthesis : (SimAction?)null, solver.Choose(at, Normal, 109, 1));
        Assert.Equal(DelicateSynthesis, solver.Choose(at, Pliant, 109, 1));
        Assert.True(RaphaelSim.TryUse(at, DelicateSynthesis, Pliant, s, out at));
        Assert.True(at.Quality >= s.MaxQuality);
        Assert.True(at.Progress >= s.MaxProgress);
    }

    [Fact]
    public void Count_two_free_syntheses_after_spending_the_last_CP_on_a_certain_touch()
    {
        var at = new SimState
        {
            Progress = 10700, Quality = 30808, InnerQuiet = 10, Cp = 18, Durability = 25
        };
        var solver = new ExpertStrategy(Settings, 1523);
        SimAction[] expected = [BasicTouch, BasicSynthesis, BasicSynthesis];
        for (var i = 0; i < expected.Length; i++)
        {
            var left = expected.Length - i;
            Assert.Equal(expected[i], solver.Choose(at, Normal, 107 + i, left));
            Assert.True(solver.CanSend(at, expected[i], Normal, true, left));
            Assert.True(RaphaelSim.TryUse(at, expected[i], Normal, Settings, out at));
        }
        Assert.Equal(0, at.Cp);
        Assert.Equal(Settings.RequiredGain, at.Quality);
        Assert.True(at.Progress >= Settings.MaxProgress);
    }

    [Fact]
    public void Count_a_low_CP_rescue_as_a_handover_unless_the_last_synthesis_is_affordable()
    {
        var s = Settings with { MaxCp = 600, MaxQuality = 31520, EnhancedGood = true };
        var at = new SimState
        {
            Progress = 10790, Quality = 27813, InnerQuiet = 10, Cp = 28, Durability = 5,
            TrainedPerfectionActive = true, Innovation = 6
        };
        var solver = new ExpertStrategy(s, 1523);
        Assert.Equal(ByregotsBlessing, solver.Choose(at, Good, 63, 2));
        Assert.False(solver.CanSend(at, ByregotsBlessing, Good, false, 2));
        Assert.True(RaphaelSim.TryUse(at, ByregotsBlessing, Good, s, out var end));
        Assert.Equal(4, end.Cp);
        Assert.False(end.IsFinal(s));
        var wins = 0;
        for (var roll = 0; roll < 100; roll++)
        {
            var c = CraftForecastConditions.Next(1523, Good, 100, (roll + .5) / 100);
            if (solver.Choose(end, c, 64, 1) is { } last)
            {
                Assert.True(c is Malleable or Pliant);
                Assert.True(solver.CanSend(end, last, c, true, 1));
                Assert.True(RaphaelSim.TryUse(end, last, c, s, out var delivered));
                Assert.True(delivered.Progress >= s.MaxProgress && delivered.Quality >= s.RequiredGain);
                wins++;
            }
            else
            {
                Assert.Null(CraftGoal.Finish(s, end, c));
                Assert.False(solver.CanSend(end, BasicSynthesis, c, true, 1));
            }
        }
        Assert.Equal(25, wins);
    }

    [Fact]
    public void Price_the_actual_last_condition_when_six_CP_could_still_finish_progress()
    {
        var at = new SimState
        {
            Progress = 10700, Quality = 30808, InnerQuiet = 10, Cp = 38, Durability = 5
        };
        var solver = new ExpertStrategy(Settings, 1523);
        Assert.Equal(TrainedFinesse, solver.Choose(at, Normal, 108, 2));
        Assert.True(solver.CanSend(at, TrainedFinesse, Normal, true, 2));
        Assert.True(RaphaelSim.TryUse(at, TrainedFinesse, Normal, Settings, out at));
        Assert.Equal(6, at.Cp);
        Assert.Equal(Settings.RequiredGain, at.Quality);
        Assert.Null(solver.Choose(at, Normal, 109, 1));
        Assert.Equal(IntensiveSynthesis, solver.Choose(at, Good, 109, 1));
        Assert.Equal(BasicSynthesis, solver.Choose(at, Malleable, 109, 1));
        Assert.Equal(CarefulSynthesis, solver.Choose(at, Pliant, 109, 1));
    }

    [Fact]
    public void A_free_touch_on_Good_can_leave_a_free_Malleable_finish()
    {
        var s = Settings with { EnhancedGood = true };
        var at = new SimState
        {
            Progress = 10700, Quality = 30289, InnerQuiet = 10, Cp = 0, Durability = 15
        };
        var solver = new ExpertStrategy(s, 1523);
        Assert.Equal(HastyTouch, solver.Choose(at, Good, 108, 2));
        Assert.False(solver.CanSend(at, HastyTouch, Good, false, 2));
        Assert.True(RaphaelSim.TryRisk(at, HastyTouch, Good, s, out var hit, out var miss));
        Assert.Equal(s.RequiredGain, hit.Quality);
        Assert.Equal(BasicSynthesis, solver.Choose(hit, Malleable, 109, 1));
        Assert.Null(solver.Choose(hit, Normal, 109, 1));
        Assert.Null(solver.Choose(miss, Malleable, 109, 1));
    }

    [Fact]
    public void Compare_exact_last_moves_even_before_ten_stacks_and_with_CP_to_spare()
    {
        var s = Settings with { EnhancedGood = true };
        var at = new SimState
        {
            Progress = 11249, Quality = 29150, InnerQuiet = 9, Cp = 225, Durability = 15
        };
        var solver = new ExpertStrategy(s, 1523);
        Assert.Equal(ByregotsBlessing, solver.Choose(at, Normal, 108, 2));
        Assert.True(RaphaelSim.TryUse(at, ByregotsBlessing, Normal, s, out at));
        Assert.Null(solver.Choose(at, Normal, 109, 1));
        Assert.Equal(DelicateSynthesis, solver.Choose(at, Good, 109, 1));
        Assert.True(RaphaelSim.TryUse(at, DelicateSynthesis, Good, s, out at));
        Assert.True(at.Quality >= s.RequiredGain);
        Assert.True(at.Progress >= s.MaxProgress);
    }

    [Fact]
    public void A_Good_Byregot_can_buy_a_final_free_touch_without_risking_durability()
    {
        var s = Settings with { EnhancedGood = true };
        var at = new SimState
        {
            Progress = 11249, Quality = 25593, InnerQuiet = 10, Cp = 27,
            Durability = 25, Innovation = 4, Manipulation = 3
        };
        var solver = new ExpertStrategy(s, 1523);
        Assert.Equal(ByregotsBlessing, solver.Choose(at, Good, 107, 3));
        Assert.True(RaphaelSim.TryUse(at, ByregotsBlessing, Good, s, out at));
        Assert.Equal(0, at.InnerQuiet);
        Assert.Equal(HastyTouch, solver.Choose(at, Normal, 108, 2));
        Assert.True(RaphaelSim.TryRisk(at, HastyTouch, Normal, s, out var hit, out var miss));
        Assert.False(miss.IsFinal(s));
        Assert.Null(solver.Choose(miss, Normal, 109, 1));
        Assert.Equal(BasicSynthesis, solver.Choose(hit, Normal, 109, 1));
    }
}
