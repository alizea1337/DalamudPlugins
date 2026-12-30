using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Provenance.Modules.Workbench.Logic;
using Xunit;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Tests;

public sealed class WorkbenchQualityTests
{
    private static readonly RecipeInfo Recipe = new(1, 21, Job.Carpenter, 100, 0, 1, false, [], RequiredQuality: 101);
    private static readonly RaphaelSolution Plan = new([100002, 100001], 100, 500, 0, new(620, 60, 120, 500, 100, 100, 100));

    [Fact]
    public void Turning_off_HQ_still_checks_the_required_quality()
    {
        var preview = WorkbenchQuality.Assess(Recipe, CraftGoal.Target(Recipe, false), Plan, 15, true, true);

        Assert.Equal(FloorState.Short, preview.Minimum.State);
        Assert.Equal(100, preview.Fixed.NormalQuality);
        Assert.Equal(RotationVerdict.NormalFailure, preview.Fixed.Verdict);
        Assert.False(preview.Expert);
    }

    [Theory]
    [InlineData(true, true, 100, true)]
    [InlineData(true, false, 100, false)]
    [InlineData(false, true, 100, false)]
    [InlineData(true, true, 99, false)]
    public void Expert_shortfalls_follow_both_switches_and_the_crafter_level(bool react, bool allowRisk, int level, bool mayTry)
    {
        var expert = Recipe with { Expert = true };
        var plan = Plan with { Sim = Plan.Sim! with { JobLevel = level } };
        var preview = WorkbenchQuality.Assess(expert, null, plan, 1523, react, allowRisk);

        Assert.Equal(mayTry, preview.Expert);
        Assert.Equal(mayTry, preview.Minimum.Risk);
        Assert.Equal(mayTry ? FloorState.Ready : FloorState.Short, preview.Minimum.State);
        Assert.Equal(RotationVerdict.NormalFailure, preview.Fixed.Verdict);
    }

    [Fact]
    public void Start_only_waits_for_compulsory_checks_including_parts()
    {
        var plain = Recipe with { RequiredQuality = 0 };
        var waiting = WorkbenchQuality.Pending(Recipe, expired: false);
        Assert.Equal(FloorState.Waiting, waiting.Minimum.State);
        Assert.Equal(FloorState.TimedOut, WorkbenchQuality.Pending(Recipe, expired: true).Minimum.State);

        var optional = WorkbenchQuality.Pending(plain, expired: false);
        Assert.Equal(FloorState.Ready, optional.Minimum.State);
        Assert.Equal(waiting.Minimum, optional.ForStart(waiting.Minimum));
        Assert.Equal(new FloorCheck(FloorState.Short, Recipe), optional.ForStart(new(FloorState.Short, Recipe)));
    }

    [Fact]
    public void Full_quality_on_normal_steps_can_still_fall_on_poor()
    {
        var plain = Recipe with { RequiredQuality = 0 };
        var plan = Plan with
        {
            Actions = [RaphaelSim.Id(Reflect), RaphaelSim.Id(Innovation), RaphaelSim.Id(ByregotsBlessing), RaphaelSim.Id(BasicSynthesis)],
            FinalQuality = 500
        };
        var preview = WorkbenchQuality.Assess(plain, null, plan, 15, true, true);

        Assert.Equal(FloorState.Ready, preview.Minimum.State);
        Assert.Equal(new RotationProof(RotationVerdict.AtRisk, 500, 426), preview.Fixed);
        Assert.True(preview.CanEstimateHq(plan.MaxQuality));
    }

    [Fact]
    public void Unsupported_steps_never_offer_HQ_odds_and_only_block_compulsory_quality()
    {
        var plan = Plan with { Actions = [0] };
        var required = WorkbenchQuality.Assess(Recipe, null, plan, 15, true, true);
        Assert.Equal(FloorState.Unverified, required.Minimum.State);
        Assert.False(required.CanEstimateHq(plan.MaxQuality));

        var optional = WorkbenchQuality.Assess(Recipe with { RequiredQuality = 0 }, null, plan, 15, true, true);
        Assert.Equal(FloorState.Ready, optional.Minimum.State);
        Assert.False(optional.CanEstimateHq(plan.MaxQuality));
    }

    [Fact]
    public void Neither_progress_only_nor_a_qualifying_expert_plan_calls_for_a_risky_attempt()
    {
        var plain = Recipe with { Expert = true, RequiredQuality = 0 };
        var speed = WorkbenchQuality.Assess(plain, CraftGoal.Target(plain, false), Plan, 1523, true, true);
        Assert.Equal(FloorState.Ready, speed.Minimum.State);
        Assert.False(speed.Expert);
        Assert.False(speed.CanEstimateHq(Plan.MaxQuality));

        var qualified = plain with { RequiredQuality = 100 };
        var preview = WorkbenchQuality.Assess(qualified, null, Plan, 1523, true, true);
        Assert.Equal(FloorState.Ready, preview.Minimum.State);
        Assert.False(preview.Expert);
        Assert.False(preview.Minimum.Risk);
        Assert.Equal(100, preview.Fixed.MinimumQuality);
    }

    [Fact]
    public void A_blocked_part_precedes_a_pending_final_and_a_part_warning_survives_a_safe_final()
    {
        var part = Recipe with { RecipeId = 2 };
        var final = Recipe with { RequiredQuality = 100 };
        var blocked = new FloorCheck(FloorState.Unverified, part);
        var warning = new FloorCheck(FloorState.Ready, part, true);

        Assert.Equal(blocked, WorkbenchQuality.Pending(final, false).ForStart(blocked));
        var preview = WorkbenchQuality.Assess(final, 100, Plan, 15, false, false);
        Assert.Equal(warning, preview.ForStart(warning));
        Assert.Equal(FloorState.Unverified, WorkbenchQuality.Assess(final, 100, Plan, 0, true, true).Minimum.State);
        Assert.Equal(FloorState.Unverified, WorkbenchQuality.Assess(final, 100, null, 15, true, true).Minimum.State);
    }
}
