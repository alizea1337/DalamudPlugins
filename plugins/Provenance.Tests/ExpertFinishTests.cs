using Provenance.Core.Logic.Crafting;
using Xunit;
using static Provenance.Core.Logic.Crafting.CraftCondition;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Tests;

public class ExpertFinishTests
{
    private static readonly SimSettings Settings = new(791, 60, 11250, 31500, 332, 346, 100) { RequiredGain = 31500 };

    [Fact]
    public void Keep_a_guaranteed_delivery_if_the_full_bar_is_out_of_reach()
    {
        var s = Settings with { MaxQuality = 31520 };
        var at = new SimState
        {
            Progress = 11249, Quality = 26317, InnerQuiet = 10, Innovation = 2,
            Cp = 74, Durability = 15
        };
        var plan = new SimAction[3];

        Assert.Equal(3, ExpertFinish.Plan(s, at, Normal, plan));
        Assert.Equal([GreatStrides, ByregotsBlessing, BasicSynthesis], plan);
        Assert.Equal(31507, Replanning.Quality(s, at, plan, Normal));
        Assert.Equal(0, ExpertFinish.Plan(s with { RequiredGain = 31508 }, at, Normal, plan));
        Assert.Equal(0, ExpertFinish.Plan(s with { RequiredGain = 0 }, at, Normal, plan));
    }

    [Fact]
    public void Delicate_synthesis_can_supply_the_last_quality_after_Byregot()
    {
        var at = new SimState
        {
            Progress = 11249, Quality = 29078, InnerQuiet = 10, Cp = 56, Durability = 15
        };
        var plan = new SimAction[2];

        Assert.Equal(2, ExpertFinish.Plan(Settings, at, Normal, plan));
        Assert.Equal([ByregotsBlessing, DelicateSynthesis], plan);
        Assert.Equal(31500, Replanning.Quality(Settings, at, plan, Normal));
        Assert.Equal(0, ExpertFinish.Plan(Settings, at with { Cp = 55 }, Normal, plan));
        Assert.Equal(0, ExpertFinish.Plan(Settings, at with { Durability = 10 }, Normal, plan));
    }

    [Fact]
    public void Keep_the_last_Delicate_synthesis_when_quality_is_optional_and_stacks_are_gone()
    {
        var s = Settings with { RequiredGain = 0 };
        var at = new SimState
        {
            Progress = 11249, Quality = 29078, InnerQuiet = 10, Cp = 56, Durability = 15
        };
        var policy = new ExpertStrategy(s, 1523);
        Assert.Equal(ByregotsBlessing, policy.Choose(at, Normal, 65, 2));
        Assert.True(RaphaelSim.TryUse(at, ByregotsBlessing, Normal, s, out at));
        Assert.Equal(0, at.InnerQuiet);
        Assert.Equal(DelicateSynthesis, policy.Choose(at, Normal, 66, 1));
        Assert.True(policy.CanSend(at, DelicateSynthesis, Normal, true, 1));
        Assert.False(policy.CanSend(at, DelicateSynthesis, Normal, false, 1));
        Assert.False(policy.CanSend(at, DelicateSynthesis, Normal, true, 0));
        Assert.Equal(BasicSynthesis, policy.Choose(at with { Cp = 31 }, Normal, 66, 1));
    }

    [Fact]
    public void Buff_before_Byregot_if_the_worker_would_already_have_to_finish_after_it()
    {
        var s = Settings with { MaxQuality = 31520 };
        var at = new SimState
        {
            Progress = 11249, Quality = 29424, InnerQuiet = 10, Cp = 56, Durability = 15
        };
        var policy = new ExpertStrategy(s, 1523);
        for (var step = 0; step < 3 && !at.IsFinal(s); step++)
        {
            var action = Assert.IsType<SimAction>(policy.Choose(at, Normal, step + 80, 3 - step));
            Assert.True(policy.CanSend(at, action, Normal, true, 3 - step));
            Assert.True(RaphaelSim.TryUse(at, action, Normal, s, out at));
        }
        Assert.True(at.Progress >= s.MaxProgress);
        Assert.True(at.Quality >= s.MaxQuality);
    }

    [Fact]
    public void A_good_roll_must_not_replace_a_proven_full_bar_with_a_lower_delivery()
    {
        var s = Settings with { MaxQuality = 31520, EnhancedGood = true };
        var at = new SimState
        {
            Progress = 11249, Quality = 23975, InnerQuiet = 10, Innovation = 1,
            Manipulation = 3, Durability = 35, Cp = 160, TrainedPerfectionAvailable = true
        };
        var policy = new ExpertStrategy(s, 1523);
        for (var step = 0; step < 6 && !at.IsFinal(s); step++)
        {
            var condition = step == 1 ? Good : Normal;
            var action = Assert.IsType<SimAction>(policy.Choose(at, condition, 53 + step, 6 - step));
            Assert.True(policy.CanSend(at, action, condition, true, 6 - step));
            Assert.True(RaphaelSim.TryUse(at, action, condition, s, out at));
        }
        Assert.True(at.Progress >= s.MaxProgress);
        Assert.True(at.Quality >= s.MaxQuality);
    }

    [Fact]
    public void After_Observe_the_discounted_Advanced_Touch_can_lock_in_the_required_quality()
    {
        var policy = new ExpertStrategy(Settings, 1523);
        var at = new SimState
        {
            Progress = 11249, Quality = 26829, InnerQuiet = 10, Innovation = 2,
            Cp = 42, Durability = 25, Combo = SimCombo.StandardTouch
        };
        // Advanced Touch and Byregot both fit under the last two turns of Innovation.
        SimAction[] expected = [AdvancedTouch, ByregotsBlessing, BasicSynthesis];
        for (var i = 0; i < expected.Length; i++)
        {
            var left = expected.Length - i;
            Assert.Equal(expected[i], policy.Choose(at, Normal, 107 + i, left));
            Assert.True(policy.CanSend(at, expected[i], Normal, true, left));
            Assert.True(RaphaelSim.TryUse(at, expected[i], Normal, Settings, out at));
        }
        Assert.Equal(0, at.Cp);
        Assert.Equal(Settings.RequiredGain, at.Quality);
        Assert.True(at.Progress >= Settings.MaxProgress);
    }

    [Theory]
    [InlineData(24773, 79, AdvancedTouch)]
    [InlineData(25033, 72, StandardTouch)]
    public void Pliant_can_pay_for_a_stronger_touch_without_a_combo(int quality, int cp, SimAction first)
    {
        var s = Settings with { MaxQuality = 31520 };
        var at = new SimState
        {
            Progress = 11249, Quality = quality, InnerQuiet = 10, Innovation = 3,
            Cp = cp, Durability = 25
        };
        var solver = new ExpertStrategy(s, 1523);
        SimAction[] expected = [first, GreatStrides, ByregotsBlessing, BasicSynthesis];
        for (var i = 0; i < expected.Length; i++)
        {
            var c = i == 0 ? Pliant : Normal;
            var left = expected.Length - i;
            Assert.Equal(expected[i], solver.Choose(at, c, 106 + i, left));
            Assert.True(solver.CanSend(at, expected[i], c, true, left));
            Assert.True(RaphaelSim.TryUse(at, expected[i], c, s, out at));
        }
        Assert.Equal(0, at.Cp);
        Assert.Equal(s.MaxQuality, at.Quality);
        Assert.True(at.Progress >= s.MaxProgress);
    }

    [Theory]
    [InlineData(124, 22987)]
    [InlineData(119, 22697)]
    public void Extra_Pliant_choices_must_leave_room_to_find_a_certain_Preparatory_Touch_finish(int cp, int quality)
    {
        var s = Settings with { MaxQuality = 31520, EnhancedGood = true };
        var at = new SimState
        {
            Progress = 11249, Quality = quality, Cp = cp, Durability = 30, InnerQuiet = 10,
            Innovation = 3, Manipulation = 3, Expedience = true
        };
        // Preparatory Touch, Observe and Advanced Touch fit the three Innovation turns.
        // Great Strides, Innovation, Byregot and Basic Synthesis can then finish on Normal.
        var solver = new ExpertStrategy(s, 1523);
        for (var i = 0; i < 17 && !at.IsFinal(s); i++)
        {
            var c = i == 0 ? Pliant : Normal;
            var move = Assert.IsType<SimAction>(solver.Choose(at, c, 93 + i, 17 - i));
            Assert.True(solver.CanSend(at, move, c, true, 17 - i));
            Assert.True(RaphaelSim.TryUse(at, move, c, s, out at));
        }
        Assert.True(at.Quality >= s.MaxQuality);
        Assert.True(at.Progress >= s.MaxProgress);
    }

    [Fact]
    public void When_only_a_Good_Byregot_will_do_keep_enough_CP_to_reach_it()
    {
        var settings = Settings with { EnhancedGood = true };
        var policy = new ExpertStrategy(settings, 1523);
        var at = new SimState
        {
            Progress = 11249, Quality = 24234, InnerQuiet = 10, Cp = 63, Durability = 15
        };
        // Innovation first would leave only 45 CP. Great Strides and Byregot cost 56.
        Assert.Equal(GreatStrides, policy.Choose(at, Normal, 107, 3));
        Assert.True(RaphaelSim.TryUse(at, GreatStrides, Normal, settings, out at));
        Assert.Equal(ByregotsBlessing, policy.Choose(at, Good, 108, 2));
        Assert.True(RaphaelSim.TryUse(at, ByregotsBlessing, Good, settings, out at));
        Assert.Equal(settings.RequiredGain, at.Quality);
        Assert.Equal(BasicSynthesis, policy.Choose(at, Normal, 109, 1));
    }

    [Theory]
    [InlineData(30808, DelicateSynthesis)]
    [InlineData(31507, BasicSynthesis)]
    public void The_planner_must_respect_an_immediate_delivery_even_if_an_extra_touch_could_cap(
        int quality, SimAction required)
    {
        var settings = Settings with { MaxQuality = 31520 };
        var at = new SimState
        {
            Progress = 11249, Quality = quality, InnerQuiet = 10, Cp = 56, Durability = 25
        };
        var plan = new SimAction[4];
        Assert.Equal(required, CraftGoal.Finish(settings, at, Normal));
        Assert.Equal(0, ExpertFinish.Plan(settings, at, Normal, plan, allowMinimum: false));
        Assert.Equal(1, ExpertFinish.Plan(settings, at, Normal, plan));
        Assert.Equal(required, plan[0]);
    }

    [Theory]
    [InlineData(10790, 28370, 28, 0, BasicSynthesis)]
    [InlineData(11249, 25560, 54, 3, BasicTouch)]
    public void Use_Good_for_Byregot_even_when_the_finish_takes_two_more_moves(
        int progress, int quality, int cp, int innovation, SimAction second)
    {
        var s = Settings with { MaxQuality = 31520, EnhancedGood = true };
        var at = new SimState
        {
            Progress = progress, Quality = quality, InnerQuiet = 10, Innovation = innovation,
            Durability = 35, Cp = cp
        };
        var policy = new ExpertStrategy(s, 1523);
        SimAction[] expected = [ByregotsBlessing, second, BasicSynthesis];
        Assert.Equal(0, ExpertFinish.Plan(s, at, Good, new SimAction[2]));
        Assert.Equal(0, ExpertFinish.Plan(s, at with { Durability = 15 }, Good, new SimAction[3]));
        for (var i = 0; i < expected.Length; i++)
        {
            var c = i == 0 ? Good : Normal;
            Assert.Equal(expected[i], policy.Choose(at, c, 104 + i, 6 - i));
            Assert.True(policy.CanSend(at, expected[i], c, true, 6 - i));
            Assert.False(policy.CanSend(at, expected[i], c, false, 6 - i));
            Assert.True(RaphaelSim.TryUse(at, expected[i], c, s, out at));
        }
        Assert.True(at.Quality >= s.MaxQuality);
        Assert.True(at.Progress >= s.MaxProgress);
    }

    [Theory]
    [InlineData(10972, 23735, 49, 20, 3, 0, 3, BasicSynthesis)]
    [InlineData(10790, 25293, 56, 25, 0, 3, 0, CarefulSynthesis)]
    public void Observe_after_Byregot_can_buy_the_last_Advanced_Touch(
        int progress, int quality, int cp, int durability, int strides, int innovation, int manipulation,
        SimAction last)
    {
        var s = Settings with { MaxQuality = 31520, EnhancedGood = true };
        var at = new SimState
        {
            Progress = progress, Quality = quality, Cp = cp, Durability = durability, InnerQuiet = 10,
            GreatStrides = strides, Innovation = innovation, Manipulation = manipulation
        };
        var solver = new ExpertStrategy(s, 1523);
        SimAction[] expected = [ByregotsBlessing, Observe, AdvancedTouch, last];
        Assert.Equal(0, ExpertFinish.Plan(s, at, Good, new SimAction[3]));
        Assert.Equal(0, ExpertFinish.Plan(s, at with { Cp = cp - 1 }, Good, new SimAction[4]));
        for (var i = 0; i < expected.Length; i++)
        {
            var c = i == 0 ? Good : Normal;
            var left = expected.Length - i;
            Assert.Equal(expected[i], solver.Choose(at, c, 106 + i, left));
            Assert.True(solver.CanSend(at, expected[i], c, true, left));
            Assert.False(solver.CanSend(at, expected[i], c, false, left));
            Assert.True(RaphaelSim.TryUse(at, expected[i], c, s, out at));
        }
        Assert.Equal(0, at.Cp);
        Assert.Equal(s.MaxQuality, at.Quality);
        Assert.True(at.Progress >= s.MaxProgress);
    }

    [Theory]
    [InlineData(Normal, 29088)]
    [InlineData(Good, 27531)]
    public void Keep_the_full_bar_if_Observe_would_expire_Final_Appraisal(CraftCondition first, int quality)
    {
        var s = Settings with { MaxQuality = 31520, EnhancedGood = true };
        var at = new SimState
        {
            Progress = 10972, Quality = quality, InnerQuiet = 10, Cp = 63,
            Durability = 25, FinalAppraisal = 2
        };
        // Byregot then Observe would force Delicate at 31,510 before Advanced Touch.
        var solver = new ExpertStrategy(s, 1523);
        for (var i = 0; i < 4 && !at.IsFinal(s); i++)
        {
            var c = i == 0 ? first : Normal;
            var move = Assert.IsType<SimAction>(solver.Choose(at, c, 106 + i, 4 - i));
            Assert.True(solver.CanSend(at, move, c, true, 4 - i));
            Assert.True(RaphaelSim.TryUse(at, move, c, s, out at));
        }
        Assert.True(at.Progress >= s.MaxProgress);
        Assert.True(at.Quality >= s.MaxQuality);
    }

    [Fact]
    public void Keep_the_post_Byregot_touch_safe_after_a_possible_delayed_Rapid()
    {
        var s = Settings with { MaxQuality = 31520, EnhancedGood = true };
        var at = new SimState
        {
            Progress = 10680, PossibleExtraProgress = 569, Quality = 27530,
            InnerQuiet = 10, Durability = 25, Cp = 56
        };
        var policy = new ExpertStrategy(s, 1523);
        for (var i = 0; i < 3; i++)
        {
            var c = i == 0 ? Good : Normal;
            var move = Assert.IsType<SimAction>(policy.Choose(at, c, 107 + i, 3 - i));
            Assert.True(policy.CanSend(at, move, c, true, 3 - i));
            Assert.True(RaphaelSim.TryUse(at, move, c, s, out at));
        }
        Assert.True(at.Quality >= s.RequiredGain);
        Assert.True(at.Progress >= s.MaxProgress);
    }

    [Fact]
    public void Keep_the_saved_post_Byregot_touch_even_when_CP_is_low_and_the_bar_is_optional()
    {
        var s = Settings with { RequiredGain = 0 };
        var at = new SimState
        {
            Progress = 11249, Quality = 29078, InnerQuiet = 10, Cp = 42, Durability = 25
        };
        var solver = new ExpertStrategy(s, 1523);
        SimAction[] expected = [ByregotsBlessing, BasicTouch, BasicSynthesis];
        Assert.Equal(3, ExpertFinish.Plan(s, at, Normal, new SimAction[3]));
        for (var i = 0; i < expected.Length; i++)
        {
            var left = expected.Length - i;
            Assert.Equal(expected[i], solver.Choose(at, Normal, 107 + i, left));
            Assert.True(solver.CanSend(at, expected[i], Normal, true, left));
            Assert.True(RaphaelSim.TryUse(at, expected[i], Normal, s, out at));
        }
        Assert.Equal(s.MaxQuality, at.Quality);
        Assert.True(at.Progress >= s.MaxProgress);
    }

    [Fact]
    public void Follow_the_saved_plan_if_CP_dips_below_the_last_synthesis_cost_before_Tricks()
    {
        var s = Settings with { MaxQuality = 31520 };
        var at = new SimState
        {
            Progress = 10790, Quality = 28732, InnerQuiet = 10, Cp = 22, Durability = 35
        };
        var solver = new ExpertStrategy(s, 1011);
        SimAction[] expected = [Innovation, TricksOfTheTrade, ByregotsBlessing, BasicSynthesis, BasicSynthesis];
        var c = GoodOmen;
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], solver.Choose(at, c, 100 + i, 10 - i));
            Assert.True(solver.CanSend(at, expected[i], c, true, 10 - i));
            Assert.True(RaphaelSim.TryUse(at, expected[i], c, s, out at));
            c = CraftConditions.AfterStep(c);
        }
        Assert.Equal(0, at.Cp);
        Assert.True(at.Quality >= s.MaxQuality);
        Assert.True(at.Progress >= s.MaxProgress);
    }

    [Fact]
    public void Start_a_certain_finish_with_only_four_CP_if_Good_is_guaranteed()
    {
        var at = new SimState
        {
            Progress = 10790, Quality = 29424, InnerQuiet = 10, Cp = 4,
            Durability = 15, TrainedPerfectionAvailable = true
        };
        var solver = new ExpertStrategy(Settings, 1011);
        SimAction[] expected =
            [TrainedPerfection, TricksOfTheTrade, ByregotsBlessing, BasicSynthesis, BasicSynthesis];
        var c = GoodOmen;
        for (var i = 0; i < expected.Length; i++)
        {
            var left = expected.Length - i;
            Assert.Equal(expected[i], solver.Choose(at, c, 105 + i, left));
            Assert.True(solver.CanSend(at, expected[i], c, true, left));
            Assert.True(RaphaelSim.TryUse(at, expected[i], c, Settings, out at));
            c = CraftConditions.AfterStep(c);
        }
        Assert.Equal(Settings.RequiredGain, at.Quality);
        Assert.True(at.Progress >= Settings.MaxProgress);
    }

    [Theory]
    [InlineData(21400, 64, BasicSynthesis)]
    [InlineData(20800, 96, DelicateSynthesis)]
    public void Include_the_post_Byregot_touch_in_the_quality_upper_bound(
        int quality, int cp, SimAction last)
    {
        var s = Settings with { MaxQuality = 31520, EnhancedGood = true };
        var at = new SimState
        {
            Progress = 11249, Quality = quality, InnerQuiet = 10, Cp = cp, Durability = 35,
            Innovation = 3, GreatStrides = 1
        };
        var plan = new SimAction[3];
        Assert.Equal(3, ExpertFinish.Plan(s, at, Good, plan));
        Assert.Equal([ByregotsBlessing, PreparatoryTouch, last], plan);
        Assert.True(Replanning.Quality(s, at, plan, Good) >= s.MaxQuality);
    }

    [Fact]
    public void A_buff_and_Delicate_can_guarantee_both_bars_with_two_inputs_even_at_high_CP()
    {
        var at = new SimState
        {
            Progress = 11249, Quality = 30600, InnerQuiet = 10, Cp = 220, Durability = 5
        };
        var solver = new ExpertStrategy(Settings, 1523);
        var move = Assert.IsType<SimAction>(solver.Choose(at, Normal, 108, 2));
        Assert.True(move is GreatStrides or Innovation);
        Assert.True(RaphaelSim.TryUse(at, move, Normal, Settings, out at));
        Assert.Equal(DelicateSynthesis, solver.Choose(at, Normal, 109, 1));
        Assert.True(RaphaelSim.TryUse(at, DelicateSynthesis, Normal, Settings, out at));
        Assert.True(at.Quality >= Settings.RequiredGain);
        Assert.True(at.Progress >= Settings.MaxProgress);
    }
}
