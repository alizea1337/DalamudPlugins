using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Combat;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.GrandCompany.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class CompanyHuntTests
{
    private static readonly DateTime Start = DateTime.UnixEpoch;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Full_bags_half_a_minute_before_the_outer_deadline_leave_the_fight_its_original_minute(bool pause)
    {
        var calm = new CombatCalm(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        calm.Begin(Start.AddMinutes(59.5));
        var outer = Start.AddHours(1);
        Assert.Equal(CompanyDeadline.Continue, CompanyHunt.Deadline(calm.Active, calm.Expired(outer), outer, outer));
        Assert.Equal(CompanyHuntAction.Wait, CompanyHunt.AfterTick(false, false, pause, false));
        Assert.Equal(CompanyDeadline.CombatTimeout,
            CompanyHunt.Deadline(calm.Active, calm.Expired(outer.AddSeconds(30)), outer.AddSeconds(30), outer));
        Assert.Equal(CompanyDeadline.PreparationTimeout, CompanyHunt.Deadline(false, false, outer, outer));
    }

    [Fact]
    public void The_one_hour_deadline_during_a_defensive_fight_waits_for_it_and_then_ends_cleanly()
    {
        var outer = Start.AddHours(1);
        Assert.Equal(CompanyDeadline.Continue, CompanyHunt.Deadline(false, false, outer, outer, defending: true));
        Assert.Equal(CompanyDeadline.Continue, CompanyHunt.Deadline(false, false, outer.AddSeconds(100), outer, defending: true));
        Assert.Equal(CompanyDeadline.PreparationTimeout, CompanyHunt.Deadline(false, false, outer.AddSeconds(101), outer, defending: false));
    }

    [Fact]
    public void A_defensive_fight_that_outlasts_the_limit_past_the_deadline_ends_terminal()
    {
        var outer = Start.AddHours(1);
        Assert.Equal(CompanyDeadline.Continue, CompanyHunt.Deadline(false, false, outer.AddSeconds(119), outer, defending: true));
        Assert.Equal(CompanyDeadline.DefenceTimeout, CompanyHunt.Deadline(false, false, outer.AddMinutes(2), outer, defending: true));
    }

    [Fact]
    public void A_defensive_fight_changes_nothing_before_the_deadline_or_after_the_last_drop()
    {
        var outer = Start.AddHours(1);
        Assert.Equal(CompanyDeadline.Continue, CompanyHunt.Deadline(false, false, outer.AddSeconds(-1), outer, defending: true));
        Assert.Equal(CompanyDeadline.Continue, CompanyHunt.Deadline(true, false, outer.AddMinutes(5), outer, defending: true));
        Assert.Equal(CompanyDeadline.CombatTimeout, CompanyHunt.Deadline(true, true, outer, outer, defending: true));
    }

    [Fact]
    public void A_pause_beside_an_attacker_ends_for_review_only_once_the_deadline_has_passed()
    {
        var outer = Start.AddHours(1);
        Assert.True(CompanyHunt.PauseNeedsReview(pausedUnderAttack: true, outer, outer));
        Assert.True(CompanyHunt.PauseNeedsReview(pausedUnderAttack: true, outer.AddSeconds(90), outer));
        // The player's own pause before the deadline stays a pause they can resume.
        Assert.False(CompanyHunt.PauseNeedsReview(pausedUnderAttack: true, outer.AddSeconds(-1), outer));
        Assert.False(CompanyHunt.PauseNeedsReview(pausedUnderAttack: false, outer.AddSeconds(90), outer));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Officer_and_next_worker_both_wait_when_a_published_success_is_revoked(bool officer)
    {
        var calm = new CombatCalm(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        calm.Begin(Start);
        calm.Check(false, Start);
        Assert.Equal(CalmState.Quiet, calm.Check(false, Start.AddSeconds(5))); // CompleteBatch
        Assert.Equal(CalmState.Waiting, calm.Check(true, Start.AddSeconds(6))); // Before PlanWork
        Assert.Equal(CompanyHuntAction.Wait, CompanyHunt.AfterTick(false, false, false, officer));
        calm.Check(false, Start.AddSeconds(7));
        var quiet = calm.Check(false, Start.AddSeconds(12)) == CalmState.Quiet;
        Assert.Equal(officer ? CompanyHuntAction.VisitOfficer : CompanyHuntAction.Continue,
            CompanyHunt.AfterTick(quiet, false, false, officer));
    }

    [Fact]
    public void A_full_hand_in_stack_at_dispatch_satisfies_the_worker_and_the_batch()
    {
        const uint fang = FakeCatalog.Fang;
        var stock = new CompanyStock(4, 0, 4, 0);
        var materials = CompanyMaterials.Build([new CompanyRequest(16, fang, 8, false, 0, 0)],
            new FakeCatalog(), new Dictionary<uint, int> { [fang] = 4 }, new PlannerOptions(), _ => stock);
        var goal = new HuntGoal(stock.NormalQuality, materials.Plan[fang]!.Remaining);
        Assert.Equal(8, goal.Target);
        Assert.True(goal.Met(8));
        Assert.Empty(materials.Skipped);
    }
}
