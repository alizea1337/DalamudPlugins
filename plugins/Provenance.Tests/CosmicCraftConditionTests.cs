using System.Linq;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class CosmicCraftConditionTests
{
    // Weaver 100 on Survey Crew Suit (38213): the numbers returned by the shipped solver in the 0.37.2 report.
    private static readonly SimSettings Suit = new(676, 60, 7800, 25100, 331, 338, 100);

    [Fact]
    public void Robust_allows_two_halved_durability_actions()
    {
        var shortRecipe = Suit with { MaxDurability = 10, MaxProgress = 397 };
        var actions = new[] { SimAction.BasicTouch, SimAction.BasicSynthesis };
        Assert.Equal(338, Replanning.Quality(shortRecipe, SimState.Start(shortRecipe), actions, CraftCondition.Robust));
    }

    [Fact]
    public void A_progress_only_plan_learns_HQ_ingredient_quality_once_from_a_matching_opening_step()
    {
        var watch = new CraftWatch(Suit with { MaxQuality = 0 }, 0, Suit.MaxQuality);
        var opening = Read(watch, CraftCondition.Normal) with { Quality = 1200 };
        Assert.NotNull(watch.Compare(opening with { Cp = 1 }, out _));
        Assert.Equal(0, watch.PredictedQuality);
        Assert.Null(watch.Compare(opening, out _));
        Assert.Equal(1200, watch.PredictedQuality);
        Assert.NotNull(watch.Compare(opening with { Quality = 1800 }, out _));
        Assert.NotNull(new CraftWatch(Suit, 0, Suit.MaxQuality).Compare(opening, out _));
    }

    private static CraftReading Read(CraftWatch watch, CraftCondition condition)
    {
        var s = watch.Predicted;
        return new(s.Progress, watch.PredictedQuality, s.Durability, s.Cp, (int)condition, s.InnerQuiet, s.Innovation,
            s.Veneration, s.GreatStrides, s.WasteNot, s.Manipulation, s.MuscleMemory, s.HeartAndSoulActive, s.TrainedPerfectionActive);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_suit_watches_natural_conditions_and_checks_the_forced_next_step(bool cosmic)
    {
        var watch = new CraftWatch(Suit, 0, Suit.MaxQuality, conditionMask: 1523, expert: cosmic);
        Assert.True(watch.CanReact(CraftCondition.Sturdy, [100379]));
        Assert.True(watch.CanReact(CraftCondition.Normal, [100379]));
        Assert.Null(watch.Compare(Read(watch, CraftCondition.Normal), out _));
        watch.Used(100379, CraftCondition.Normal);
        Assert.NotNull(watch.Compare(Read(watch, CraftCondition.GoodOmen), out _));
        Assert.Null(watch.Compare(Read(watch, CraftCondition.Robust), out _));
        watch.Used(100475, CraftCondition.Robust);
        Assert.NotNull(watch.Compare(Read(watch, CraftCondition.Normal), out _));
        Assert.Null(watch.Compare(Read(watch, CraftCondition.Sturdy), out _));
        watch.Used(19297, CraftCondition.Sturdy);
        Assert.Null(watch.Compare(Read(watch, CraftCondition.Good), out _));
        watch.Used(100403, CraftCondition.Good);
        Assert.Null(watch.Compare(Read(watch, CraftCondition.Good), out _));
        Assert.NotNull(watch.Compare(Read(watch, CraftCondition.Excellent), out _));
    }

    [Fact]
    public void Unknown_recipe_conditions_keep_the_watch_off_and_Robust_can_force_a_sturdy_step_outside_the_mask()
    {
        Assert.False(CraftConditions.SupportedMask(0));
        Assert.Null(CraftWatch.For(Suit, 0, 25100, [100379], -1, out var why, conditionMask: 1 | (1 << 11), expert: true));
        Assert.Contains("condition mask", why);
        const int cosmicMaskWithoutSturdy = 1363;
        var watch = new CraftWatch(Suit, 0, Suit.MaxQuality, cosmicMaskWithoutSturdy, expert: true);
        watch.Used(100379, CraftCondition.Normal);
        Assert.NotNull(watch.Compare(Read(watch, CraftCondition.Sturdy), out _));
        watch.Used(100475, CraftCondition.Robust);
        Assert.Null(watch.Compare(Read(watch, CraftCondition.Sturdy), out _));
    }

    [Fact]
    public void Miracle_rerolls_the_same_step_and_its_last_roll_can_outlive_the_buff()
    {
        var watch = new CraftWatch(Suit, 0, Suit.MaxQuality, conditionMask: 515, expert: true);
        watch.Miracle = true;
        watch.ConditionRerolled();
        Assert.Null(watch.Compare(Read(watch, CraftCondition.Primed), out _));
        // Muscle Memory is first-step-only and remains available after the duty action.
        watch.Used(100379, CraftCondition.Primed);
        Assert.True(watch.Active);
        watch.Miracle = false;
        Assert.Null(watch.Compare(Read(watch, CraftCondition.Pliant), out _));
        watch.Used(19297, CraftCondition.Pliant);
        Assert.NotNull(watch.Compare(Read(watch, CraftCondition.Pliant), out _));
        Assert.Null(watch.Compare(Read(watch, CraftCondition.GoodOmen), out _));
        watch.Used(100475, CraftCondition.GoodOmen);
        Assert.NotNull(watch.Compare(Read(watch, CraftCondition.Normal), out _));
        Assert.Null(watch.Compare(Read(watch, CraftCondition.Good), out _));
    }

    [Theory]
    [InlineData(false, 507)]
    [InlineData(true, 591)]
    public void The_equipped_tools_Good_bonus_is_used_after_a_Good_Omen(bool enhanced, int quality)
    {
        var shortRecipe = Suit with { MaxProgress = 397, HeartAndSoul = true };
        var watch = new CraftWatch(shortRecipe, 0, shortRecipe.MaxQuality, conditionMask: 515, expert: true, enhancedGood: enhanced);
        // The specialist action retains Good Omen, Observe advances the step and the next touch has Good.
        Assert.Equal(quality, Replanning.Quality(watch.Settings, watch.Predicted,
            [SimAction.HeartAndSoul, SimAction.Observe, SimAction.BasicTouch, SimAction.BasicSynthesis], CraftCondition.GoodOmen));
    }

    [Theory]
    [InlineData(CraftCondition.GoodOmen, "normal")]
    [InlineData(CraftCondition.Robust, "sturdy")]
    public void The_shipping_solver_can_price_this_step_while_the_watch_checks_the_guaranteed_next_step(CraftCondition condition, string wire)
        => Assert.StartsWith($"solve 1 {wire} ", ServeProtocol.Solve(1, SimState.Start(Suit), condition));

    [Fact]
    public void The_run_can_report_only_expert_condition_reactions()
    {
        Assert.Equal("Reacted to 3 steps (2 re-planned).", ConditionReaction.Summary(0, 0, -1, 16701, 2, other: 3));
        Assert.Equal("Reacted to 1 Good step and 1 other step.", ConditionReaction.Summary(1, 0, -1, 16701, other: 1));
    }

    [Fact]
    public void The_reported_rotation_can_still_make_quality_on_Malleable_when_Raphael_is_busy()
    {
        uint[] rotation = [100379, 100475, 19297, 100403, 100203, 100403, 100203, 19004, 100227, 100467,
            100002, 100443, 19004, 100227, 100002, 100004, 100411, 100467, 19004, 100227, 100002, 100004,
            100411, 19004, 100010, 100411, 260, 100339, 100001];
        var watch = CraftWatch.For(Suit, 0, 25100, rotation, 16701, out var why, conditionMask: 1523, expert: true);
        Assert.True(watch != null, why);
        foreach (var id in rotation.Take(3)) watch.Used(id, CraftCondition.Normal);
        // On this roll the fixed rotation finishes at step six, before the first touch.
        Assert.Equal(0, Replanning.Quality(Suit, watch.Predicted, RaphaelSim.FromIds(rotation[3..])!, CraftCondition.Malleable));
        var edit = watch.React(CraftCondition.Malleable, rotation[3..]);
        Assert.NotNull(edit);
        Assert.True(edit.Value.Choice.ChosenQuality > 0);
        Assert.Equal(edit.Value.Choice.ChosenQuality,
            Replanning.Quality(Suit, watch.Predicted, RaphaelSim.FromIds(edit.Value.Actions)!, CraftCondition.Malleable));
        // The shipping serve binary's answer for this exact state (other future rolls Normal).
        uint[] proposed = [100403, 100323, 19004, 100323, 100002, 100443, 100227, 100467, 19004, 100323,
            100227, 100010, 100411, 260, 19004, 100010, 100411, 100435, 100435, 260, 19004, 100010,
            100411, 260, 100339, 100001];
        Assert.NotNull(watch.Replan(CraftCondition.Malleable, rotation[3..], proposed, out var quality, out _, out _));
        Assert.Equal(18003, quality);
    }
}
