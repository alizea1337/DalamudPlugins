using System.Linq;
using Provenance.Core.Logic.Crafting;
using Xunit;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Tests;

public sealed class RotationSafetyTests
{
    private static readonly SimSettings Craft = new(200, 60, 120, 500, 100, 100, 100);

    private static RaphaelSolution Plan(params SimAction[] actions) =>
        new(actions.Select(RaphaelSim.Id).ToArray(), -1, 500, 0, Craft);

    [Fact]
    public void Normal_completion_requires_both_progress_and_the_minimum_quality()
    {
        var shortOfQuality = RotationSafety.Check(Plan(BasicTouch, BasicSynthesis), CraftConditions.OrdinaryMask, 101);
        Assert.Equal(RotationVerdict.NormalFailure, shortOfQuality.Verdict);
        Assert.Equal(100, shortOfQuality.NormalQuality);

        var shortOfProgress = RotationSafety.Check(Plan(BasicTouch), CraftConditions.OrdinaryMask, 100);
        Assert.Equal(RotationVerdict.NormalFailure, shortOfProgress.Verdict);
        Assert.Null(shortOfProgress.NormalQuality);
    }

    [Theory]
    [InlineData(0, 426, RotationVerdict.Guaranteed, 426)]
    [InlineData(0, 427, RotationVerdict.AtRisk, 426)]
    [InlineData(73, 500, RotationVerdict.AtRisk, 499)]
    [InlineData(74, 500, RotationVerdict.Guaranteed, 500)]
    public void Excellent_on_innovation_forces_a_poor_blessing(int initial, int required, RotationVerdict verdict, int minimum)
    {
        // Reflect adds 300. Blessing adds 252 normally but only 126 on Poor.
        var answer = Plan(Reflect, Innovation, ByregotsBlessing, BasicSynthesis) with
        {
            InitialQuality = initial, Sim = Craft with { MaxQuality = 500 - initial }
        };
        var proof = RotationSafety.Check(answer, CraftConditions.OrdinaryMask, required);
        Assert.Equal(verdict, proof.Verdict);
        Assert.Equal(500, proof.NormalQuality);
        Assert.Equal(minimum, proof.MinimumQuality);
    }

    [Theory]
    [InlineData(435, 210, RotationVerdict.Guaranteed, 210)]
    [InlineData(435, 211, RotationVerdict.AtRisk, 210)]
    [InlineData(1, 330, RotationVerdict.Guaranteed, 330)]
    public void Malleable_can_finish_on_a_touch_before_the_last_touch(int conditions, int required, RotationVerdict verdict, int minimum)
    {
        // At level 100, Delicate Synthesis makes 150 progress on Normal, 225 on Malleable.
        var answer = Plan(BasicTouch, DelicateSynthesis, BasicTouch, BasicSynthesis) with { Sim = Craft with { MaxProgress = 225 } };
        var proof = RotationSafety.Check(answer, conditions, required);
        Assert.Equal(verdict, proof.Verdict);
        Assert.Equal(330, proof.NormalQuality);
        Assert.Equal(minimum, proof.MinimumQuality);
    }

    [Fact]
    public void Primed_waste_not_can_block_a_later_prudent_action()
    {
        // Four steps use up Waste Not on Normal. On Primed the buff has two left.
        var answer = Plan(Reflect, WasteNot, Observe, Observe, Observe, Observe, PrudentSynthesis);
        var proof = RotationSafety.Check(answer, 435, 300);
        Assert.Equal(RotationVerdict.AtRisk, proof.Verdict);
        Assert.Equal(300, proof.NormalQuality);
        Assert.Null(proof.MinimumQuality);
    }

    [Fact]
    public void The_opening_condition_is_normal_even_on_an_expert_recipe()
    {
        // Malleable on the very first move would have ended this before the touch.
        var answer = Plan(BasicSynthesis, BasicTouch, BasicSynthesis) with { Sim = Craft with { MaxProgress = 180 } };
        Assert.Equal(new RotationProof(RotationVerdict.Guaranteed, 100, 100), RotationSafety.Check(answer, 435, 100));
    }

    [Fact]
    public void A_longer_veneration_can_finish_early_without_malleable()
    {
        var answer = Plan(Observe, Veneration, Observe, Observe, Observe, Observe, BasicSynthesis, BasicTouch, BasicSynthesis)
            with { Sim = Craft with { MaxProgress = 180 } };
        var primed = 1 | (1 << (int)CraftCondition.Primed);
        Assert.Equal(new RotationProof(RotationVerdict.AtRisk, 100, 0), RotationSafety.Check(answer, primed, 100));
    }

    [Fact]
    public void Missing_or_inconsistent_evidence_leaves_the_result_unknown()
    {
        const int ordinary = CraftConditions.OrdinaryMask;
        var valid = Plan(BasicTouch, BasicSynthesis);
        Assert.Equal(RotationVerdict.Unknown, RotationSafety.Check(valid, 0, 100).Verdict);
        Assert.Equal(RotationVerdict.Unknown, RotationSafety.Check(valid, 1 | (1 << 11), 100).Verdict);
        Assert.Equal(RotationVerdict.Unknown, RotationSafety.Check(valid with { Sim = null }, ordinary, 100).Verdict);
        Assert.Equal(RotationVerdict.Unknown, RotationSafety.Check(valid with { FinalQuality = 110 }, ordinary, 100).Verdict);
        Assert.Equal(RotationVerdict.Unknown, RotationSafety.Check(valid with { Actions = [0] }, ordinary, 100).Verdict);
        var tooLong = Plan(Enumerable.Repeat(BasicSynthesis, 129).ToArray());
        Assert.Equal(RotationVerdict.Unknown, RotationSafety.Check(tooLong, ordinary, 0).Verdict);
    }

    [Fact]
    public void Uncertain_action_rules_do_not_get_a_guarantee()
    {
        const int ordinary = CraftConditions.OrdinaryMask;
        Assert.Equal(RotationVerdict.Unknown, RotationSafety.Check(Plan(RapidSynthesis), ordinary, 0).Verdict);
        var disputed = Plan(StandardTouch, AdvancedTouch, BasicSynthesis);
        Assert.Equal(RotationVerdict.Unknown, RotationSafety.Check(disputed, ordinary, 100).Verdict);
        var quick = Plan(QuickInnovation, Reflect, BasicSynthesis) with { Sim = Craft with { QuickInnovation = true } };
        Assert.Equal(RotationVerdict.Unknown, RotationSafety.Check(quick, 435, 300).Verdict);
        var steady = Plan(Reflect, StellarSteadyHand, RapidSynthesis) with { Sim = Craft with { SteadyHandCharges = 1 } };
        Assert.Equal(RotationVerdict.Unknown, RotationSafety.Check(steady, 435, 300).Verdict);
    }

    [Fact]
    public void Two_separate_poor_steps_can_break_a_plan_that_survives_either_one_alone()
    {
        // With two Excellent Observes, the touch makes 60 instead of 120 and the blessing
        // 104 instead of 208. Heart and Soul takes no step, so the second Poor must survive it.
        var answer = Plan(Reflect, Observe, BasicTouch, Observe, Observe, HeartAndSoul, ByregotsBlessing, BasicSynthesis)
            with { Sim = Craft with { HeartAndSoul = true } };
        Assert.Equal(new RotationProof(RotationVerdict.AtRisk, 500, 464),
            RotationSafety.Check(answer, CraftConditions.OrdinaryMask, 500));
    }

    // Real 5,953 / 5,605 / 791 answers at level 100, no specialist or HQ materials.
    // The solver targets the minimum and reports raw quality, which can exceed the recipe cap.
    [Fact]
    public void Majestic_polish_can_fall_further_than_one_poor_blessing()
    {
        var polish = new RaphaelSolution(
            [100379, 4574, 19297, 4639, 100403, 100323, 100323, 19004, 100299, 100299, 100299,
             100299, 100003, 260, 19004, 100299, 260, 100339, 100323], 14257, 14204, 0,
            new SimSettings(791, 35, 5622, 14200, 316, 306, 100));
        // All 85,525 legal sequences. Excellent at steps 5, 8 and 17 gives the worst case.
        Assert.Equal(new RotationProof(RotationVerdict.AtRisk, 14204, 11258),
            RotationSafety.Check(polish, CraftConditions.OrdinaryMask, 14200));
    }

    [Fact]
    public void Aetherial_arbor_still_reaches_maximum_quality_on_its_earliest_finish()
    {
        var arbor = new RaphaelSolution(
            [100387, 19297, 100403, 100427, 100403, 100323, 100467, 19004, 100227, 100323, 100002, 100004, 100475,
             260, 19004, 100299, 100002, 100004, 100411, 100467, 260, 19004, 100299, 260, 100339, 19297, 100403, 100403],
            20100, 20066, 0, new SimSettings(791, 70, 9240, 20000, 332, 346, 100));
        Assert.Equal(new RotationProof(RotationVerdict.Guaranteed, 20066, 20066), RotationSafety.Check(arbor, 1011, 20000));
    }
}
