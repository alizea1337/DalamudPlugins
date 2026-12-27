namespace MitReminder.Tests;

public sealed class ConflictTests
{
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
