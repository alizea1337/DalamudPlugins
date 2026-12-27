namespace MitReminder.Tests;

public class ActionsTests
{
    [Theory]
    [InlineData("Feint", "DRG", 100, 7549, 15000, 90000)]
    [InlineData("Zermürben", "MNK", 90, 7549, 10000, 90000)]
    [InlineData("Stumpfsinn", "RDM", 97, 7560, 10000, 90000)]
    [InlineData("Addle", "PCT", 98, 7560, 15000, 90000)]
    [InlineData("Reflexion", "WAR", 98, 7535, 15000, 60000)]
    [InlineData("Troubadour", "BRD", 80, 7405, 15000, 120000)]
    [InlineData("Taktiker", "MCH", 90, 16889, 15000, 90000)]
    [InlineData("Shield Samba", "DNC", 70, 16012, 15000, 120000)]
    [InlineData("Guardian", "PLD", 100, 36920, 15000, 120000)]
    [InlineData("Sentinel", "PLD", 90, 17, 15000, 120000)]
    [InlineData("Aquaveil", "WHM", 100, 25861, 8000, 60000)]
    public void Uses_effective_level_and_localised_name(string name, string job, int level, uint id, int duration, int recast)
    {
        var skill = Actions.Find(name, level)!;
        Assert.True(skill.Available(job, level));
        Assert.Equal(id, skill.Id);
        Assert.Equal(duration, skill.DurationMs);
        Assert.Equal(recast, skill.RecastMs);
    }

    [Fact]
    public void One_job_can_occupy_either_melee_slot_but_cannot_use_another_jobs_skill()
    {
        var plan = Exchange.Read(ExchangeTests.Example());
        var check = Planner.Check(plan, "M1", "RDM", 100);
        Assert.Contains("RDM", check[0].Problem);
        Assert.Equal("Addle", Planner.Suggest(plan, 0, "RDM", 100)?.Name);
        Assert.Equal("Troubadour", Planner.Suggest(plan, 0, "BRD", 100)?.Name);
        Assert.Equal("DRG", plan.Jobs!["M1"]);
        Assert.Equal("Feint", plan.Uses[0].Action);
        Assert.Null(Planner.Check(plan, "M1", "DRG", 100)[0].Problem);
        plan.Uses.Add(new Assignment("p1-fixer-1", "R1", "Tactician", -4000));
        Assert.Null(Planner.Suggest(plan, 0, "BRD", 100));
    }

    [Fact]
    public void The_two_feints_are_82400_ms_apart_and_cover_uses_the_synced_duration()
    {
        var plan = Exchange.Read(ExchangeTests.Example());
        var normal = Planner.Check(plan);
        Assert.Equal(82400, normal[1].Press - normal[0].Press);
        Assert.All(normal, row => Assert.True(row.Active, row.Problem));
        Assert.Contains("duration", Planner.Check(plan, "M2", "SAM", 90)[1].Problem);
        plan.Uses[1] = plan.Uses[1] with { Slot = "M1" };
        var conflict = Planner.Check(plan);
        Assert.Contains("recast", conflict[0].Problem);
        Assert.Equal(conflict[0].Problem, conflict[1].Problem);
        plan.Uses[0] = plan.Uses[0] with { Enabled = false };
        Assert.True(Planner.Check(plan)[1].Active);
    }

    [Fact]
    public void Shared_recasts_charges_and_mutually_exclusive_paths_are_distinct()
    {
        var plan = Exchange.Read(ExchangeTests.Example()) with
        {
            Events = [new("a", "P1", 5000, "A", "custom"), new("b", "P1", 10000, "B", "custom"),
                      new("c", "P1", 17000, "C", "custom")],
            Uses = [new("a", "MT", "Bloodwhetting", 0), new("b", "MT", "Nascent Flash", 0, "OT")]
        };
        Assert.All(Planner.Check(plan), r => Assert.Contains("recast", r.Problem));
        plan.Uses.Clear();
        foreach (var hit in plan.Events)
            plan.Uses.Add(new Assignment(hit.Id, "MT", "Oblation", 0, "OT"));
        Assert.All(Planner.Check(plan)[..2], r => Assert.False(r.Active));
        plan.Events[0] = plan.Events[0] with { Branch = "north" };
        plan.Events[1] = plan.Events[1] with { Branch = "south" };
        Assert.All(Planner.Check(plan), r => Assert.True(r.Active, r.Problem));
    }

    [Theory]
    [InlineData("Feint", "OT", -3000)]
    [InlineData("Feint", null, -16000)]
    [InlineData("Aquaveil", null, -3000)]
    [InlineData("Nascent Flash", "M1", -3000)]
    [InlineData("Magick Barrier", null, -3000)]
    [InlineData("Feint", null, -15000)]
    [InlineData("Never learned", null, -1000)]
    public void Unsupported_uses_are_visible_but_inactive(string name, string? target, int offset)
    {
        var plan = Exchange.Read(ExchangeTests.Example()) with
        {
            Jobs = null, Events = [new("a", "P1", 15600, "A", "raidwide", "physical")],
            Uses = [new("a", "M1", name, offset, target)]
        };
        Assert.False(Planner.Check(plan)[0].Active);
    }

    [Fact]
    public void All_synced_jobs_have_a_defensive_option_and_upgrades_do_not_overlap()
    {
        Assert.Equal(21, PlanRules.Jobs.Length);
        Assert.Equal(Actions.All.Length, Actions.All.Select(a => a.Id).Distinct().Count());
        foreach (var job in PlanRules.Jobs)
            foreach (var level in new[] { 70, 80, 90, 100 })
                Assert.Contains(Actions.All, a => a.Available(job, level));
        Assert.False(Actions.Find("Sentinel", 100)!.Available("PLD", 100));
        Assert.False(Actions.Find("Guardian", 90)!.Available("PLD", 90));
        Assert.Equal(2, Actions.Find("Divine Benison", 90)!.Charges);
        Assert.Equal(1, Actions.Find("Divine Benison", 80)!.Charges);
    }
}
