namespace MitReminder.Tests;

public sealed class ConflictTests
{
    [Theory]
    [InlineData("M9S", "p1-b883-1", "p1-b883-3", true)]
    [InlineData("M9S", "p1-b883-1", "p1-b39f-2", false)]
    [InlineData("M9S", "p1-b883-1", "p1-b39f-1", true)]
    [InlineData("M9S", "p1-b34e-1-cast", "p1-b34e-2-cast", true)]
    [InlineData("M11S", "p1-b40b-1", "p1-b415-2", true)]
    [InlineData("M11S", "p1-b40b-1", "p1-b40f-2", false)]
    [InlineData("M11S", "p1-b7bd-1-cast", "p1-b45a-1-cast", false)]
    public void Recasts_distinguish_separate_decisions_from_alternatives(string fight, string a, string b, bool conflict)
    {
        var plan = EncounterData.For(fight).Template() with
        {
            Uses = [new(a, "R1", "Tactician", -3000), new(b, "R1", "Tactician", -3000)]
        };
        Assert.All(Planner.Check(plan), row => Assert.Equal(!conflict, row.Active));
    }

    [Fact]
    public void Charge_checks_cover_every_combination_without_combining_alternatives()
    {
        var plan = EncounterData.For("M9S").Template() with
        {
            Uses =
            [
                new("p1-b883-1", "MT", "Oblation", -3000, "OT"),
                new("p1-b39f-2", "MT", "Oblation", -3000, "OT"),
                new("p1-b883-3", "MT", "Oblation", -3000, "OT"),
                new("p1-b39f-4", "MT", "Oblation", -3000, "OT")
            ]
        };
        Assert.All(Planner.Check(plan), row => Assert.True(row.Active, row.Problem));
        plan.Events.Add(new("extra", "P1", 440000, "Extra hit", "custom"));
        plan.Uses.Add(new("extra", "MT", "Oblation", 0, "OT"));
        Assert.All(Planner.Check(plan), row => Assert.Contains("recast", row.Problem));
    }

    [Fact]
    public void Overlap_checks_cross_independent_branches_but_skip_opposite_options()
    {
        var plan = EncounterData.For("M9S").Template() with
        {
            Uses = [new("p1-b883-2", "MT", "Reprisal", -1000), new("p1-b883-3", "OT", "Reprisal", -5000)]
        };
        Assert.All(Planner.Check(plan), row => Assert.Contains("do not stack", row.Problem));
        plan.Uses[1] = new("p1-b39f-1", "OT", "Reprisal", -5000);
        Assert.All(Planner.Check(plan), row => Assert.True(row.Active, row.Problem));
    }

    [Fact]
    public void Separate_tank_shields_survive_import_and_a_later_refresh_checks_the_right_target()
    {
        var plan = EncounterData.For("M12S").Template() with
        {
            Jobs = new() { ["H2"] = "SCH" },
            Uses =
            [
                new("p1-buster-1", "H2", "Adloquium", -9000, "MT"),
                new("p1-buster-1", "H2", "Adloquium", -6000, "OT")
            ]
        };
        var imported = Import.Read(Exchange.Write(plan), "M12S", "P1").Plan;
        Assert.Empty(imported.Review);
        Assert.Equal(plan.Uses, imported.Uses);

        plan.Uses.Add(new("p1-buster-1", "H2", "Adloquium", -3000, "MT"));
        var rows = Planner.Check(plan);
        Assert.True(rows[1].Active, rows[1].Problem);
        Assert.Contains("do not stack", rows[0].Problem);
        Assert.Equal(rows[0].Problem, rows[2].Problem);
    }

    [Theory]
    [InlineData("Eukrasian Diagnosis", "OT", true)]
    [InlineData("Eukrasian Diagnosis", "MT", false)]
    [InlineData("Eukrasian Prognosis", null, false)]
    public void Scholar_and_sage_barriers_only_conflict_on_shared_recipients(string name, string? target, bool compatible)
    {
        var plan = EncounterData.For("TOP").Template() with
        {
            Jobs = new() { ["H1"] = "SCH", ["H2"] = "SGE" },
            Uses =
            [
                new("p6-7baa-1", "H1", "Adloquium", -5600, "MT"),
                new("p6-7baa-1", "H2", name, -2300, target)
            ]
        };
        Assert.All(Planner.Check(plan), row => Assert.Equal(compatible, row.Active));
        if (compatible)
        {
            plan.Uses.Insert(1, new("p6-7baa-1", "H1", "Deployment Tactics", -3300, "MT"));
            Assert.Contains("do not stack", Planner.Check(plan)[2].Problem);
        }
    }
}
