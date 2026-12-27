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
    public void The_two_feints_are_82600_ms_apart_and_cover_uses_the_synced_duration()
    {
        var plan = Exchange.Read(ExchangeTests.Example());
        var normal = Planner.Check(plan);
        Assert.Equal(82600, normal[1].Press - normal[0].Press);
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

    [Fact]
    public void Recast_review_follows_a_chain_but_stops_after_enough_time_to_recover()
    {
        var plan = Exchange.Read(ExchangeTests.Example()) with
        {
            Events = [new("a", "P1", 5000, "A", "custom"), new("b", "P1", 85000, "B", "custom"),
                new("c", "P1", 105000, "C", "custom"), new("d", "P1", 200000, "D", "custom")],
            Uses = [new("a", "M1", "Feint", 0), new("b", "M1", "Feint", 0),
                new("c", "M1", "Feint", 0), new("d", "M1", "Feint", 0)]
        };
        var check = Planner.Check(plan);
        Assert.All(check[..3], row => Assert.Contains("recast", row.Problem));
        Assert.True(check[3].Active);
    }

    [Fact]
    public void A_skill_from_an_unavailable_job_cannot_block_a_valid_skill_in_the_same_recast_group()
    {
        var plan = Exchange.Read(ExchangeTests.Example()) with
        {
            Uses = [new("p1-fixer-1", "M1", "Rampart", -3000), new("p1-fixer-1", "M1", "Addle", -2000)]
        };
        var check = Planner.Check(plan, "M1", "RDM", 100);
        Assert.False(check[0].Active);
        Assert.True(check[1].Active, check[1].Problem);
    }

    [Theory]
    [InlineData("raidwide", "physical")]
    [InlineData("conditional-tankbuster", "magical")]
    public void Every_linked_hit_must_be_compatible_with_the_use(string kind, string damage)
    {
        var plan = Exchange.Read(ExchangeTests.Example()) with
        {
            Events = [new("a", "P1", 10000, "A", "raidwide", "magical"), new("b", "P1", 14000, "B", kind, damage)],
            Uses = [new("a", "R2", "Magick Barrier", -3000, Covers: ["b"])]
        };
        Assert.False(Planner.Check(plan)[0].Active);
    }

    [Fact]
    public void No_enemy_substitution_for_an_unresolved_stack_but_a_party_buff_can_still_work()
    {
        var plan = Exchange.Read(ExchangeTests.Example());
        Assert.Null(Planner.Suggest(plan, 1, "RDM", 100));
        Assert.Equal("Troubadour", Planner.Suggest(plan, 1, "BRD", 100)?.Name);
    }

    [Fact]
    public void Early_reuse_across_an_unknown_phase_transition_is_flagged_for_a_live_recast_check()
    {
        var plan = Exchange.Read(ExchangeTests.Example()) with
        {
            Uses = [new("p1-fixer-2", "M1", "Feint", -3000), new("p2-aflame-1", "M1", "Feint", -3000)]
        };
        var rows = Planner.Check(plan);
        Assert.False(rows[0].CheckRecast);
        Assert.True(rows[1].CheckRecast);
        Assert.True(rows[1].Active);
        plan.Uses[0] = plan.Uses[0] with { Enabled = false };
        Assert.False(Planner.Check(plan)[1].CheckRecast);
    }

    [Fact]
    public void Live_jobs_match_the_profile_choices_and_offer_only_usable_default_mitigation()
    {
        uint[] ids = [19, 21, 32, 37, 24, 28, 33, 40, 20, 22, 30, 34, 39, 41, 23, 31, 38, 25, 27, 35, 42];
        Assert.Equal(PlanRules.Jobs, ids.Select(Actions.Job));
        Assert.Equal(["BRD", "MCH", "DNC", "BLM", "SMN", "RDM", "PCT"],
            PlanRules.Jobs.Where(Actions.IsRanged));
        foreach (var job in PlanRules.Jobs)
        {
            if (job is "WHM" or "SCH" or "AST" or "SGE")
                Assert.Null(Actions.PartyMitigation(job));
            else
                Assert.True(Actions.Find(Actions.PartyMitigation(job)!, 100)?.Available(job, 100));
        }
        Assert.Null(Actions.Job(uint.MaxValue));
        Assert.False(Actions.IsRanged(null));
        Assert.Null(Actions.PartyMitigation("BLU"));
    }
}
