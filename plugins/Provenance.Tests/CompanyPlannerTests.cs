using System;
using System.Linq;
using Provenance.Modules.GrandCompany.Logic;
using Xunit;

namespace Provenance.Tests;

public class CompanyPlannerTests
{
    private static readonly CompanyRequest Carpenter = new(8, 510, 1, false, 300, 1000);
    private static readonly CompanyRequest Miner = new(16, 520, 10, true, 400, 2000);
    private static readonly CompanyRequest Fisher = new(18, 530, 3, true, 200, 800);
    private static readonly CompanyLevel Learning = new(49, 50, 5000);
    private static readonly CompanyLevel Capped = new(50, 50, 0);
    private static readonly CompanySelection All = new(true, true);

    private static CompanyDay Day(params CompanyRequest[] rows) => new(1, DateTimeOffset.UnixEpoch.AddDays(1), rows);

    [Fact]
    public void Stars_jobs_and_levelling_combine_without_letting_locked_or_unrelated_jobs_in()
    {
        var day = Day(Carpenter, Miner, Fisher, Miner with { JobId = 17 }, Miner with { JobId = 19 });
        CompanyLevel Level(uint job) => job switch { 16 => Capped, 17 => default, _ => Learning };
        Assert.Equal([Carpenter, Miner, Fisher], new CompanyPlan(day, All, Level).Requests);
        var starred = All with { BonusOnly = true, ExcludedJobs = CompanySelection.JobBit(18) };
        Assert.Equal(Miner, Assert.Single(new CompanyPlan(day, starred, Level).Requests));
        Assert.False(starred.IncludesJob(18));
        Assert.Empty(new CompanyPlan(day, starred with { Levelling = true }, Level).Requests);
        Assert.Empty(new CompanyPlan(day, starred with { Provisioning = false }, Level).Requests);
    }

    [Fact]
    public void Newly_capped_jobs_are_left_alone_after_preparation_and_new_jobs_are_never_added()
    {
        var level = Learning;
        var plan = new CompanyPlan(Day(Carpenter), All with { Levelling = true }, _ => level);
        Assert.Equal(CompanyStep.Prepare, plan.Next(Day(Carpenter), _ => 0, false).Step);
        level = Capped;
        Assert.Equal(CompanyStep.Done, plan.Next(Day(Carpenter, Miner), _ => 99, true).Step);
    }

    [Fact]
    public void The_officer_cannot_unstar_a_selected_request_and_still_get_the_item()
    {
        var plan = new CompanyPlan(Day(Miner), All with { BonusOnly = true }, _ => Learning);
        Assert.Equal(CompanyStep.Changed, plan.Next(Day(Miner with { Bonus = false }), _ => 99, true).Step);
    }

    [Fact]
    public void Excluding_every_job_disables_start_even_with_both_categories_ticked()
    {
        var none = All with { ExcludedJobs = Enumerable.Range(8, 11).Sum(j => CompanySelection.JobBit((uint)j)) };
        Assert.False(none.AnyJob);
        Assert.True((none with { ExcludedJobs = none.ExcludedJobs ^ CompanySelection.JobBit(18) }).AnyJob);
    }
}
