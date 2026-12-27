namespace MitReminder.Tests;

public sealed class PartyPlanTests
{
    [Fact]
    public void Party_example_imports_all_slots_and_only_asks_for_the_two_Meteor_targets()
    {
        var text = ExchangeTests.Example("top-party");
        var plan = Import.Read(text, "TOP", "P1").Plan;
        Assert.Equal(Exchange.Write(Exchange.Read(text)), Exchange.Write(plan));
        Assert.All(Visit.Slots, slot => Assert.Contains(plan.Uses, use => use.Slot == slot));
        Assert.All(Planner.Check(plan), row => Assert.True(row.Active, row.Problem));
        var editor = new Editor(plan);
        Assert.Equal(2, editor.Decisions);
        Assert.Equal(["R1", "R2"], editor.Items.Where(i => !i.IsNote).Select(i => i.Draft.Target));
        Assert.Equal("Tactician", Assert.Single(editor.Items, i => i.Kind == ReviewKind.Optional).Draft.Action);
        Assert.Equal("MT", Assert.Single(editor.Items, i => i.Kind == ReviewKind.LimitBreak).Draft.Slot);
        Assert.Equal("H1", Assert.Single(editor.Items, i => i.Kind == ReviewKind.Note).Question.Slot);
    }

    [Theory]
    [InlineData("Liturgy of the Bell", "WHM", 25862, 20000, 180000)]
    [InlineData("Aspected Helios", "AST", 3601, 15000, 2500)]
    [InlineData("Macrocosmos", "AST", 25874, 15000, 180000)]
    [InlineData("Dissipation", "SCH", 3587, 30000, 180000)]
    [InlineData("Summon Seraph", "SCH", 16545, 22000, 120000)]
    [InlineData("Zoe", "SGE", 24300, 30000, 90000)]
    [InlineData("Physis II", "SGE", 24302, 10000, 60000)]
    public void Party_support_survives_TOP_import_as_a_planning_entry(
        string action, string job, uint id, int duration, int recast)
    {
        var slot = job is "SCH" or "SGE" ? "H2" : "H1";
        var plan = EncounterData.For("TOP").Template() with
        {
            Jobs = new() { [slot] = job },
            Uses = [new("p3-7b55-1", slot, action, -5000)]
        };
        var preview = Import.Read(Exchange.Write(plan), "TOP", "P1");
        Assert.Empty(preview.Plan.Review);
        var row = Assert.Single(Planner.Check(preview.Plan));
        Assert.True(row.Active, row.Problem);
        Assert.Equal(id, row.Skill!.Id);
        Assert.Equal(duration, row.Skill.DurationMs);
        Assert.Equal(recast, row.Skill.RecastMs);
        Assert.False(ReminderQueue.CanRemind(row));
        Assert.False(Planner.Check(plan, slot, "DRK", 90)[0].Active);
    }

    [Fact]
    public void Spreadlo_and_the_next_shield_are_separate_uses_after_the_first_hit()
    {
        var plan = EncounterData.For("TOP").Template() with
        {
            Jobs = new() { ["H2"] = "SCH" },
            Uses =
            [
                new("p6-7baa-1", "H2", "Adloquium", -5600, "H2"),
                new("p6-7baa-1", "H2", "Deployment Tactics", -2300, "H2"),
                new("p6-7baa-2", "H2", "Succor", -13700)
            ]
        };
        var preview = Import.Read(Exchange.Write(plan), "TOP", "P1");
        Assert.Empty(preview.Plan.Review);
        Assert.Equal(plan.Uses, preview.Plan.Uses);
        Assert.All(Planner.Check(preview.Plan), row => Assert.False(ReminderQueue.CanRemind(row)));
    }

    [Theory]
    [InlineData("Succor", "SCH")]
    [InlineData("Eukrasian Prognosis", "SGE")]
    public void Barrier_recasts_can_follow_damage_but_cannot_stack_on_the_same_hit(string action, string job)
    {
        var plan = EncounterData.For("TOP").Template() with
        {
            Jobs = new() { ["H2"] = job },
            Uses = [new("p6-7ba8-2", "H2", action, -4300), new("p6-7fbb-1", "H2", action, -6000)]
        };
        Assert.All(Planner.Check(plan), row => Assert.True(row.Active, row.Problem));
        plan.Uses[0] = new("p6-7fbb-1", "H2", action, -12000);
        Assert.All(Planner.Check(plan), row => Assert.Contains("do not stack", row.Problem));
    }

    [Theory]
    [InlineData("H1", "H2", -5800, -1800)]
    [InlineData("H2", "H2", -3000, -1800)]
    [InlineData("H2", "H2", -2300, -4000)]
    public void A_spread_needs_the_same_target_and_a_finished_cast(string adloTarget, string deployTarget, int adlo, int deploy)
    {
        var plan = EncounterData.For("TOP").Template() with
        {
            Jobs = new() { ["H2"] = "SCH" },
            Uses =
            [
                new("p6-7baa-1", "H2", "Adloquium", adlo, adloTarget),
                new("p6-7baa-1", "H2", "Deployment Tactics", deploy, deployTarget)
            ]
        };
        Assert.All(Planner.Check(plan), row => Assert.False(row.Active));
    }

    [Fact]
    public void Only_explicit_LPDU_party_instructions_are_notes()
    {
        var note = new Question("Party note · P6!D9", "Wait for the debuff.", "p6-7bb6-1", "H1");
        var plan = EncounterData.For("TOP").Template() with
        {
            TimelineVersion = "7.58h1 · 2 / LPDU TOP · Tank timings v1",
            Review =
            [
                note, note with { Action = "Temperance" }, note with { Ref = "P6!D9" },
                note with { Event = null }, note with { Target = "H2" }
            ]
        };
        var editor = new Editor(Exchange.Read(Exchange.Write(plan)));
        Assert.Equal(ReviewKind.Note, editor.Items[0].Kind);
        Assert.False(editor.Items[0].CanPlan);
        Assert.Equal(4, editor.Decisions);
        Assert.Single(editor.Filter("", "H1"), r => r.Notes == 1);
        Assert.All(new Editor(plan with { TimelineVersion = "Personal" }).Items, i => Assert.False(i.IsNote));
    }

    [Fact]
    public void The_optional_Machinist_use_is_a_choice_without_a_second_automatic_press()
    {
        var option = new Question("P4!J5", "Save for Delta by default.", "p4-7b7f-2", "R1", "Tactician", -4600);
        var plan = EncounterData.For("TOP").Template() with
        {
            TimelineVersion = "7.58h1 · 2 / LPDU TOP · Tank timings v1",
            Jobs = new() { ["R1"] = "MCH" },
            Review = [option, option with { Action = "Dismantle" }, option with { Slot = "M1" }]
        };
        var editor = new Editor(plan);
        Assert.Equal(ReviewKind.Optional, editor.Items[0].Kind);
        Assert.Equal(2, editor.Decisions);
        Assert.Empty(editor.Plan.Uses);
        editor.Resolve(0, editor.Items[0].Draft);
        Assert.Equal("Tactician", Assert.Single(editor.Plan.Uses).Action);
    }

    [Fact]
    public void Clocks_do_not_consume_barriers_and_different_healers_cannot_stack_them()
    {
        var plan = EncounterData.For("TOP").Template() with
        {
            Jobs = new() { ["H1"] = "SGE", ["H2"] = "SCH" },
            Uses =
            [
                new("p3-7b55-1-cast", "H1", "Eukrasian Prognosis", -1800),
                new("p3-7b55-1", "H2", "Succor", -3600)
            ]
        };
        Assert.All(Planner.Check(plan), row => Assert.Contains("do not stack", row.Problem));
        plan.Uses[0] = new("p3-7b55-1", "H1", "Eukrasian Prognosis", -1800);
        Assert.All(Planner.Check(plan), row => Assert.Contains("do not stack", row.Problem));
    }

    [Fact]
    public void Support_actions_keep_their_level_sync_limits()
    {
        Assert.Equal(120000, Actions.Find("Zoe", 87)!.RecastMs);
        Assert.Equal(15000, Actions.Find("Physis II", 98)!.DurationMs);
        Assert.False(Actions.Find("Aspected Helios", 96)!.Available("AST", 96));
        Assert.False(Actions.Find("Liturgy of the Bell", 80)!.Available("WHM", 80));
    }

    [Fact]
    public void The_shield_landing_time_decides_whether_a_refresh_follows_the_hit()
    {
        var plan = EncounterData.For("TOP").Template() with
        {
            Jobs = new() { ["H2"] = "SCH" },
            Uses = [new("p6-7fbb-1", "H2", "Succor", -3700), new("p6-7fbb-3", "H2", "Succor", -6700)]
        };
        Assert.All(Planner.Check(plan), row => Assert.True(row.Active, row.Problem));
        var index = plan.Events.FindIndex(e => e.Id == "p6-7fbb-1");
        plan.Events[index] = plan.Events[index] with { Kind = "other", DamageType = "none", Area = "none" };
        Assert.All(Planner.Check(plan), row => Assert.Contains("do not stack", row.Problem));
    }

    [Theory]
    [InlineData(-4500, -4500, false)]
    [InlineData(-6500, -4500, false)]
    [InlineData(-4500, -6500, false)]
    [InlineData(-7000, -4500, true)]
    public void Macrocosmos_also_occupies_the_spell_recast(int macro, int helios, bool valid)
    {
        var plan = EncounterData.For("TOP").Template() with
        {
            Jobs = new() { ["H1"] = "AST" },
            Uses = [new("p3-7b55-1", "H1", "Macrocosmos", macro), new("p3-7b55-1", "H1", "Aspected Helios", helios)]
        };
        Assert.All(Planner.Check(plan), row => Assert.Equal(valid, row.Active));
        plan.Uses[1] = new("p3-7b64-1", "H1", "Macrocosmos", -4000);
        Assert.All(Planner.Check(plan), row => Assert.Contains("recast", row.Problem));
    }

    [Fact]
    public void A_party_option_without_a_proposed_time_or_with_an_unexpected_target_stays_in_review()
    {
        var row = new Question("P4!J5", "Check time.", "p4-7b7f-2", "R1", "Tactician");
        var plan = EncounterData.For("TOP").Template() with
        {
            TimelineVersion = "7.58h1 · 2 / LPDU TOP · Tank timings v1",
            Review = [row, row with { OffsetMs = -3500, Target = "OT" }]
        };
        Assert.Equal(2, new Editor(plan).Decisions);
    }

    [Fact]
    public void Spreadlo_can_cover_simultaneous_tank_and_party_hits_with_different_event_ids()
    {
        var plan = EncounterData.For("TOP").Template() with
        {
            Jobs = new() { ["H2"] = "SCH" },
            Uses =
            [
                new("p6-7ba7-1", "H2", "Adloquium", -5600, "MT"),
                new("p6-7ba8-1", "H2", "Deployment Tactics", -2300, "MT")
            ]
        };
        var preview = Import.Read(Exchange.Write(plan), "TOP", "P1");
        Assert.Empty(preview.Plan.Review);
        Assert.Equal(plan.Uses, preview.Plan.Uses);
    }
}
