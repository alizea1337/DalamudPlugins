using System;
using Provenance.Modules.GrandCompany.Logic;
using Xunit;

namespace Provenance.Tests;

public class CompanyPlanTests
{
    private static readonly DateTimeOffset Reset = new(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);
    private static readonly CompanyRequest Carpenter = new(8, 510, 1, false, 300, 1000);
    private static readonly CompanyRequest Miner = new(16, 520, 10, true, 400, 2000);
    private static readonly CompanyRequest Fisher = new(18, 530, 3, false, 200, 800);

    private static CompanyDay Day(params CompanyRequest[] rows) => new(1, Reset, rows);

    [Fact]
    public void The_four_armoury_purchases_do_not_block_the_seven_ready_deliveries_or_trigger_an_empty_visit()
    {
        CompanyRequest[] gear =
        [
            new(10, 2468, 1, false, 8, 420), new(11, 1681, 1, false, 8, 420),
            new(13, 3307, 1, false, 8, 420), new(14, 1958, 1, false, 8, 420),
        ];
        var day = Day([.. gear, new(8, 3742, 1, false, 8, 0), new(9, 2546, 1, false, 8, 0), new(12, 2631, 1, false, 8, 0),
            new(15, 4650, 3, false, 8, 0), new(16, 5106, 10, false, 8, 0), new(17, 5509, 10, false, 8, 0), new(18, 4925, 1, false, 12, 0)]);
        var plan = new CompanyPlan(day, supply: true, provisioning: true);
        var chest = new System.Collections.Generic.HashSet<uint> { 2468, 1681, 3307, 1958 };
        int Bags(uint id) => chest.Contains(id) ? 0 : 10;

        for (var i = 0; i < 7; i++)
        {
            var ready = plan.Next(day, Bags, prepared: true);
            Assert.Equal(CompanyStep.HandIn, ready.Step);
            Assert.False(CompanyPlan.OnlyArmouryLeft(plan.Pending, chest, Bags));
            plan.Confirm(Assert.Single(ready.Requests).JobId);
        }
        Assert.Equal(CompanyStep.Short, plan.Next(day, Bags, prepared: true).Step);
        Assert.True(CompanyPlan.OnlyArmouryLeft(plan.Pending, chest, Bags));
        Assert.False(CompanyPlan.OnlyArmouryLeft([], chest, Bags));
        Assert.False(CompanyPlan.OnlyArmouryLeft(plan.Pending, chest, id => id == 1958 ? 1 : 0));
        chest.Remove(1958);
        Assert.Equal(1958u, Assert.Single(plan.Next(day, Bags, prepared: true).Requests).ItemId);
    }

    [Fact]
    public void The_last_officer_visit_only_suggests_experience_for_the_current_company_day_and_job()
    {
        var day = Day(Carpenter, Miner with { Experience = 0 });
        var before = Reset.AddSeconds(-1).ToUnixTimeSeconds();
        Assert.Equal(Carpenter, day.ExperienceRequest(8, 1, before));
        Assert.Null(day.ExperienceRequest(8, 2, before));
        Assert.Null(day.ExperienceRequest(8, 1, Reset.ToUnixTimeSeconds()));
        Assert.Null(day.ExperienceRequest(16, 1, before));
        Assert.Null(day.ExperienceRequest(18, 1, before));
    }

    [Fact]
    public void At_the_officer_hand_in_a_ready_request_before_leaving_to_get_the_rest()
    {
        var day = Day(Carpenter, Miner, Fisher);
        var plan = new CompanyPlan(day, supply: true, provisioning: true);
        var next = plan.Next(day, id => id == Miner.ItemId ? 10 : 0, prepared: false);
        Assert.Equal(CompanyStep.HandIn, next.Step);
        Assert.Equal(Miner, Assert.Single(next.Requests));
    }

    [Fact]
    public void Prepare_full_remaining_quantities_so_partial_stock_is_only_subtracted_once()
    {
        var day = Day(Carpenter, Miner, Fisher);
        var plan = new CompanyPlan(day, supply: false, provisioning: true);
        var next = plan.Next(Day(Carpenter, Miner), _ => 4, prepared: false);
        Assert.Equal(CompanyStep.Prepare, next.Step);
        Assert.Equal(Miner, Assert.Single(next.Requests));
        Assert.Equal(10, next.Requests[0].Quantity);
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 2)]
    [InlineData(false, false, 0)]
    public void Only_selected_supply_and_provisioning_jobs_can_be_delivered(bool supply, bool provisioning, int count)
    {
        var day = Day(Carpenter, Miner, Fisher, new CompanyRequest(19, 540, 1, true, 10, 0));
        Assert.Equal(count, new CompanyPlan(day, supply, provisioning).Requests.Count);
    }

    [Fact]
    public void An_empty_live_list_after_a_manual_hand_in_finishes_without_a_second_delivery()
    {
        var plan = new CompanyPlan(Day(Carpenter), true, true);
        Assert.Equal(CompanyStep.Done, plan.Next(Day(), _ => 99, false).Step);
    }

    [Fact]
    public void A_changed_day_company_or_item_never_uses_yesterdays_plan()
    {
        var day = Day(Carpenter);
        var plan = new CompanyPlan(day, true, true);
        var changed = new[] { day with { Reset = Reset.AddDays(1) }, day with { Company = 2 },
            Day(Carpenter with { ItemId = 765 }), Day(Carpenter with { Quantity = 2 }) };
        foreach (var live in changed)
            Assert.Equal(CompanyStep.Changed, plan.Next(live, _ => 99, false).Step);
    }

    [Fact]
    public void A_short_delivery_after_preparation_has_a_way_out()
    {
        var plan = new CompanyPlan(Day(Miner), true, true);
        var next = plan.Next(Day(Miner), _ => 9, true);
        Assert.Equal(CompanyStep.Short, next.Step);
        Assert.Equal(Miner, Assert.Single(next.Requests));
    }
}
