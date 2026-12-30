namespace MitReminder.Tests;

public class ActionFilterTests
{
    [Theory]
    [InlineData("Expedient", true, false)]
    [InlineData("Sacred Soil", true, true)]
    [InlineData("Accession", false, true)]
    public void A_Scholar_can_preview_direct_actions_even_when_they_are_planning_only(
        string name, bool direct, bool planningOnly)
    {
        var skill = Assert.Single(new ActionFilter("SCH", 100).Search(name));
        Assert.Equal(direct, skill.Direct);
        Assert.Equal(planningOnly, skill.PlanningOnly);
    }

    [Theory]
    [InlineData(null, "SAM", "Feint")]
    [InlineData("RDM", "SAM", "Addle")]
    [InlineData(null, null, "Feint")]
    public void The_draft_uses_the_planned_or_preview_job_even_when_the_picker_is_locked_to_GNB(
        string? preview, string? planned, string expected)
    {
        var picker = ActionFilter.ForPlayer("GNB", 100, 90, planned);
        Assert.Equal("GNB", picker.Job);
        var draft = ActionFilter.ForAssignment("M1", "M1", preview, planned, 90);
        Assert.Equal(expected, draft.DefaultAction("M1"));
    }

    [Fact]
    public void The_confirmed_job_only_overrides_the_position_owned_by_the_player()
    {
        Assert.Equal("Addle", ActionFilter.ForAssignment("M1", "M1", "RDM", "SAM", 90).DefaultAction("M1"));
        Assert.Equal("Feint", ActionFilter.ForAssignment("M2", "M1", "RDM", "SAM", 90).DefaultAction("M2"));
    }

    [Theory]
    [InlineData(90, "Aspected Helios")]
    [InlineData(95, "Aspected Helios")]
    [InlineData(96, "Helios Conjunction")]
    [InlineData(100, "Helios Conjunction")]
    public void Astrologian_has_one_level_appropriate_Helios(int level, string name)
    {
        var skill = Assert.Single(new ActionFilter("AST", level).Search("helios"));
        Assert.Equal(name, skill.Name);
        Assert.Equal("review", skill.Mode);
        Assert.Equal(2500, skill.GlobalRecastMs);
    }

    [Fact]
    public void The_upgraded_regen_imports_as_a_planning_entry()
    {
        var result = Import.Read("Time|H1|Offset\n0:15.2|Helios in Konjunktion|-3", "M12S", "P1");
        var use = Assert.Single(result.Plan.Uses);
        Assert.Equal("Helios Conjunction", use.Action);
        var skill = Actions.Find(use.Action, 100)!;
        Assert.Equal(37030u, skill.Id);
        Assert.Equal(3601u, skill.AdjustedFrom);
        Assert.Equal(1500, skill.CastMs);
        Assert.Equal(15000, skill.DurationMs);
    }

    [Theory]
    [InlineData("GNB", 90, "M1", "Reprisal")]
    [InlineData("RDM", 90, "M1", "Addle")]
    [InlineData("MCH", 50, "R1", "")]
    [InlineData("WHM", 100, "MT", "")]
    [InlineData(null, 90, "OT", "Reprisal")]
    [InlineData(null, 90, "M1", "Feint")]
    public void Starting_an_assignment_never_suggests_an_incompatible_role_action(
        string? job, int level, string slot, string expected)
    {
        Assert.Equal(expected, new ActionFilter(job, level).DefaultAction(slot));
    }

    [Theory]
    [InlineData("GNB", 100, 90, "Nebula", "Great Nebula")]
    [InlineData("GNB", 80, 90, "Heart of Stone", "Heart of Corundum")]
    [InlineData("GNB", 100, 100, "Great Nebula", "Nebula")]
    [InlineData("DRK", 100, 70, "Shadow Wall", "Shadowed Vigil")]
    [InlineData("DRK", 100, 100, "Shadowed Vigil", "Shadow Wall")]
    public void The_equipped_job_and_lower_level_win_over_the_planned_job(
        string job, int level, int sync, string usable, string unavailable)
    {
        var filter = ActionFilter.ForPlayer(job, level, sync, "SCH");
        var skills = filter.Search("");
        Assert.Equal(job, filter.Job);
        Assert.Equal(Math.Min(level, sync), filter.Level);
        Assert.Contains(skills, s => s.Name == usable);
        Assert.Contains(skills, s => s.Name == "Reprisal");
        Assert.DoesNotContain(skills, s => s.Name == unavailable || s.Name == "Sacred Soil");
        Assert.All(skills, s => Assert.True(s.Available(job, filter.Level)));
    }

    [Fact]
    public void Each_job_lists_every_eligible_catalogue_entry_including_role_and_planning_actions()
    {
        foreach (var job in Actions.JobCodes)
            foreach (int level in new[] { 70, 80, 90, 100 })
            {
                var wanted = Actions.All.Where(s => s.Jobs.Split(' ').Contains(job) &&
                    level >= s.MinLevel && level <= s.MaxLevel).Select(s => s.Name).Order(StringComparer.OrdinalIgnoreCase);
                var actual = new ActionFilter(job, level).Search("   ");
                Assert.Equal(wanted, actual.Select(s => s.Name));
                Assert.All(actual, s => Assert.Equal(Actions.Find(s.Name, level)!.RecastMs, s.RecastMs));
            }
    }

    [Theory]
    [InlineData("  cORUn  ", "Heart of Corundum")]
    [InlineData("heart cor", "Heart of Corundum")]
    [InlineData("COR heARt", "Heart of Corundum")]
    [InlineData("Herz Korunds", "Heart of Corundum")]
    [InlineData("reflexion", "Reprisal")]
    [InlineData("HOC", "Heart of Corundum")]
    public void Partial_words_aliases_and_initials_find_the_canonical_name(string query, string wanted)
    {
        var matches = new ActionFilter("GNB", 90).Search(query);
        Assert.Equal(wanted, Assert.Single(matches).Name);
    }

    [Fact]
    public void Searching_never_unlocks_another_job_and_an_unknown_job_uses_a_clear_fallback()
    {
        var live = ActionFilter.ForPlayer("DRK", 100, 90, "GNB");
        Assert.Empty(live.Search("corundum"));
        Assert.Empty(live.Search("zzzz"));
        Assert.Equal("GNB", ActionFilter.ForPlayer(null, 0, 90, "GNB").Job);
        Assert.Equal("GNB", ActionFilter.ForPlayer("BTN", 100, 90, "GNB").Job);
        var all = ActionFilter.ForPlayer(null, 0, 90, null);
        Assert.Null(all.Job);
        Assert.Equal(90, all.Level);
        Assert.Equal("Heart of Corundum", Assert.Single(all.Search("corundum")).Name);
        Assert.Empty(all.Search("Great Nebula"));
        Assert.Empty(new ActionFilter("MCH", 2).Search(""));
    }
}
