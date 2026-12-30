using System;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Xunit;
using static Provenance.Core.Logic.Crafting.CraftAdviceReason;

namespace Provenance.Tests;

public sealed class HybridAdviceTests
{
    private static readonly DateTime Now = new(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
    private static readonly RecipeInfo Recipe = new(88, 123, Job.Carpenter, 75, 0, 1, false, []);
    private static readonly RaphaelRequest Request = new(88, 100, 5500, 5100, 500, true, false, null);
    private static readonly SimSettings Settings = new(500, 60, 120, 1000, 100, 100, 100);
    private static readonly RaphaelSolution Plan = new([100002, 100001], 100, 1000, 0, Settings);
    private static readonly CraftReading Opening = new(0, 0, 60, 500, 0, 0, 0, 0, 0, 0, 0, 0, false, false);
    private static readonly CraftAdviceFrame First = new(88, 1, Opening, 8, 100, 5500, 5100, 500);
    private static readonly CraftAdviceFrame Second = First with
    {
        Step = 2,
        Reading = Opening with { Quality = 100, Durability = 50, Cp = 482, InnerQuiet = 1 },
    };
    private static CraftAdviceSession Start() => new(Recipe, Plan, CraftConditions.OrdinaryMask, Request);

    [Fact]
    public void The_first_hint_needs_a_confirmed_opening_and_repeats_without_advancing()
    {
        var session = Start();
        Assert.Equal(new CraftAdvice(Busy), session.Observe(First, Now));
        var touch = new CraftAdvice(Ready, 100002, 1);
        Assert.Equal(touch, session.Observe(First, Now.AddMilliseconds(25)));
        Assert.Equal(touch, session.Observe(First, Now.AddSeconds(3)));
    }

    private static CraftAdvice Confirm(CraftAdviceSession session, CraftAdviceFrame frame)
    {
        session.Observe(frame, Now);
        return session.Observe(frame, Now.AddMilliseconds(10));
    }

    [Fact]
    public void A_confirmed_touch_leaves_only_the_synthesis_and_no_hint_on_completion()
    {
        var session = Start();
        Assert.Equal(Ready, Confirm(session, First).Reason);
        Assert.Equal(new CraftAdvice(Busy), session.Observe(Second, Now.AddSeconds(1)));
        Assert.Equal(new CraftAdvice(Ready, 100001, 2), session.Observe(Second, Now.AddSeconds(2)));
        var end = Second with { Step = 3, Reading = Second.Reading with { Progress = 120, Durability = 40 } };
        Assert.Equal(new CraftAdvice(Finished), session.Observe(end, Now.AddSeconds(3)));
    }

    [Fact]
    public void A_late_attach_or_an_unobserved_step_never_skips_forward()
    {
        Assert.Equal(new CraftAdvice(FirstStep), Confirm(Start(), Second));
        var session = Start();
        Confirm(session, First);
        Assert.Equal(new CraftAdvice(Mismatch), session.Observe(Second with { Step = 3 }, Now));
        Assert.Equal(new CraftAdvice(Mismatch), session.Observe(First, Now));
    }

    [Fact]
    public void Stale_status_or_conditions_invalidate_the_advice_until_a_new_session()
    {
        foreach (var changed in new[]
        {
            Opening with { ConditionCode = 1 }, Opening with { Cp = 499 }, Opening with { Progress = 1 },
            Opening with { InnerQuiet = 1 }, Opening with { Innovation = 4 }, Opening with { HeartAndSoul = true },
            Opening with { FinalAppraisal = 5 }, Opening with { TrainedPerfection = true },
        })
        {
            var session = Start();
            Confirm(session, First);
            Assert.Equal(new CraftAdvice(Mismatch), session.Observe(First with { Reading = changed }, Now));
            Assert.Equal(new CraftAdvice(Mismatch), Confirm(session, First));
        }
    }

    [Fact]
    public void A_different_manual_action_discards_the_remaining_rotation()
    {
        var session = Start();
        Confirm(session, First);
        var observed = Second with { Reading = Opening with { Cp = 493 } }; // Observe instead of Basic Touch.
        Assert.Equal(new CraftAdvice(Mismatch), Confirm(session, observed));
        Assert.Equal(new CraftAdvice(Mismatch), Confirm(session, Second));
        Assert.Equal(new CraftAdvice(WrongRecipe), Confirm(Start(), First with { RecipeId = 90 }));
    }

    [Fact]
    public void The_live_job_stats_and_exact_starting_quality_have_to_match()
    {
        foreach (var other in new[]
        {
            First with { Job = 9 }, First with { Level = 99 }, First with { Control = 5150 },
            First with { Craftsmanship = 5501 }, First with { MaxCp = 510 },
            First with { Reading = Opening with { Quality = 1 } },
        })
            Assert.Equal(new CraftAdvice(Mismatch), Confirm(Start(), other));

        var progressOnly = Plan with { Sim = Settings with { MaxQuality = 0 } };
        var session = new CraftAdviceSession(Recipe, progressOnly, 15, Request);
        Assert.Equal(new CraftAdvice(Mismatch), Confirm(session, First with { Reading = Opening with { Quality = 100 } }));
    }

    [Fact]
    public void Never_hint_a_specialist_duty_chance_or_non_advancing_action()
    {
        foreach (var action in new[] { SimAction.HeartAndSoul, SimAction.QuickInnovation, SimAction.StellarSteadyHand,
            SimAction.FinalAppraisal, SimAction.HastyTouch, SimAction.RapidSynthesis, SimAction.DaringTouch })
        {
            var solution = Plan with
            {
                Sim = Settings with { HeartAndSoul = true, QuickInnovation = true, SteadyHandCharges = 1 },
                Actions = [100002, RaphaelSim.Id(action), 100001],
            };
            var session = new CraftAdviceSession(Recipe, solution, 15, Request);
            Assert.Equal(new CraftAdvice(Unsupported), Confirm(session, First));
        }
    }

    [Fact]
    public void No_hint_from_a_food_or_medicine_projection_or_malformed_solve()
    {
        foreach (var request in new[] { Request with { Food = 5000 }, Request with { Potion = 7000 } })
            Assert.Equal(new CraftAdvice(Unsupported), Confirm(new(Recipe, Plan, 15, request), First));
        foreach (var result in new[]
        {
            Plan with { FinalQuality = -1 }, Plan with { Sim = null }, Plan with { Actions = [] },
            Plan with { Actions = [100002, 0] }, Plan with { Actions = new uint[129] },
        })
            Assert.Equal(new CraftAdvice(Unsupported), Confirm(new(Recipe, result, 15, Request), First));
        Assert.Equal(new CraftAdvice(Unsupported), Confirm(new(Recipe, Plan, 0, Request), First));
    }

    [Fact]
    public void On_Good_a_verified_extra_touch_can_improve_the_result_and_the_next_step_tracks_the_edit()
    {
        var session = Start();
        Confirm(session, First);
        var good = Second with { Reading = Second.Reading with { ConditionCode = (int)CraftCondition.Good } };
        Assert.Equal(new CraftAdvice(Ready, 100128, 2), Confirm(session, good)); // Precise Touch.
        var next = Second with { Step = 3, Reading = Second.Reading with { Quality = 347, Durability = 40, Cp = 464, InnerQuiet = 3 } };
        Assert.Equal(new CraftAdvice(Ready, 100001, 3), Confirm(session, next));
    }

    [Fact]
    public void Never_recommend_finishing_below_a_required_quality_floor()
    {
        var recipe = Recipe with { RequiredQuality = 101 };
        Assert.Equal(new CraftAdvice(Unsupported), Confirm(new(recipe, Plan, 15, Request), First));
        var withMaterials = Plan with { InitialQuality = 1, FinalQuality = 101 };
        var session = new CraftAdviceSession(recipe, withMaterials, 15, Request);
        Assert.Equal(new CraftAdvice(Ready, 100002, 1), Confirm(session, First with { Reading = Opening with { Quality = 1 } }));
    }

    [Fact]
    public void A_Poor_touch_after_Excellent_must_leave_a_qualifying_finish()
    {
        // Taking the second Observe on Excellent would force the planned touch onto Poor.
        // Using a touch now instead keeps the minimum reachable.
        var plan = Plan with { Actions = [100010, 100010, 100002, 100001] };
        var recipe = Recipe with { RequiredQuality = 100 };
        var session = new CraftAdviceSession(recipe, plan, 15, Request);
        Assert.Equal(new CraftAdvice(Ready, 100010, 1), Confirm(session, First));
        var excellent = First with { Step = 2, Reading = Opening with { Cp = 493, ConditionCode = (int)CraftCondition.Excellent } };
        var next = Confirm(session, excellent);
        Assert.Equal(Ready, next.Reason);
        Assert.True(next.RaphaelId is 100002 or 100128);
    }

    [Fact]
    public void Queued_or_active_input_clears_the_hint_until_the_next_matching_step()
    {
        var session = Start();
        Confirm(session, First);
        Assert.Equal(new CraftAdvice(Busy), session.WaitForAction(Now.AddSeconds(1)));
        Assert.Equal(new CraftAdvice(Busy), session.Observe(First, Now.AddSeconds(2)));
        Assert.Equal(new CraftAdvice(Busy), session.Observe(Second, Now.AddSeconds(3)));
        Assert.Equal(new CraftAdvice(Ready, 100001, 2), session.Observe(Second, Now.AddSeconds(4)));
    }

    [Fact]
    public void An_unresolved_input_times_out_instead_of_showing_the_previous_hint()
    {
        var session = Start();
        Confirm(session, First);
        session.WaitForAction(Now);
        Assert.Equal(new CraftAdvice(Unavailable), session.Observe(First, Now.AddSeconds(6)));
        Assert.Equal(new CraftAdvice(Unavailable), Confirm(session, Second));
        Assert.Equal(new CraftAdvice(Ready, 100002, 1), Confirm(Start(), First));
    }

    [Fact]
    public void A_same_step_buff_after_input_is_not_a_new_opening()
    {
        var session = Start();
        Confirm(session, First);
        session.WaitForAction(Now);
        var appraisal = First with { Reading = Opening with { FinalAppraisal = 5, Cp = 499 } };
        Assert.Equal(new CraftAdvice(Mismatch), session.Observe(appraisal, Now.AddMilliseconds(10)));
        Assert.Equal(new CraftAdvice(Mismatch), session.Observe(First, Now.AddMilliseconds(20)));
    }

    [Fact]
    public void An_enhanced_tool_changes_the_expected_quality_of_the_next_frame()
    {
        var session = new CraftAdviceSession(Recipe, Plan, 15, Request, enhancedGood: true);
        Confirm(session, First);
        var good = Second with { Reading = Second.Reading with { ConditionCode = (int)CraftCondition.Good } };
        Assert.Equal(100128u, Confirm(session, good).RaphaelId);
        var next = Second with { Step = 3, Reading = Second.Reading with { Quality = 388, Durability = 40, Cp = 464, InnerQuiet = 3 } };
        Assert.Equal(new CraftAdvice(Ready, 100001, 3), Confirm(session, next));
    }

    [Theory]
    [InlineData(100004, 100411, 417)] // Standard then Advanced Touch requires the discount.
    [InlineData(100002, 100443, 330)] // Refined Touch requires Basic Touch.
    [InlineData(100002, 100004, 360)] // Standard Touch would cost more after another Standard.
    public void Identical_touch_readings_cannot_establish_a_hidden_combo(int second, int third, int quality)
    {
        var capped = Plan with
        {
            Actions = [100002, (uint)second, (uint)third, 100001], MaxQuality = 100,
            Sim = Settings with { MaxQuality = 100 }, FinalQuality = quality,
        };
        var session = new CraftAdviceSession(Recipe, capped, 15, Request);
        Assert.Equal(Ready, Confirm(session, First).Reason);
        Assert.Equal(new CraftAdvice(Ready, (uint)second, 2), Confirm(session, Second));
        Assert.Equal(new CraftAdvice(Mismatch), Confirm(session, AfterTwoTouches(100)));
    }

    [Fact]
    public void A_capped_touch_can_still_be_followed_by_a_combo_independent_synthesis()
    {
        var plan = Plan with
        {
            Actions = [100002, 100004, 100001], MaxQuality = 100, Sim = Settings with { MaxQuality = 100 }, FinalQuality = 237,
        };
        var session = new CraftAdviceSession(Recipe, plan, 15, Request);
        Confirm(session, First);
        Confirm(session, Second);
        Assert.Equal(new CraftAdvice(Ready, 100001, 3), Confirm(session, AfterTwoTouches(100)));
    }

    [Fact]
    public void Uncapped_quality_distinguishes_the_discounted_Standard_Touch()
    {
        var plan = Plan with { Actions = [100002, 100004, 100411, 100001], FinalQuality = 417 };
        var session = new CraftAdviceSession(Recipe, plan, 15, Request);
        Confirm(session, First);
        Confirm(session, Second);
        Assert.Equal(new CraftAdvice(Ready, 100411, 3), Confirm(session, AfterTwoTouches(237)));
    }

    private static CraftAdviceFrame AfterTwoTouches(int quality)
        => Second with { Step = 3, Reading = Second.Reading with { Quality = quality, Cp = 464, Durability = 40, InnerQuiet = 2 } };
}
