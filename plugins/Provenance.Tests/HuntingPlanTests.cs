using System.Numerics;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public class HuntingPlanTests
{
    private static HuntingTarget Target(uint row, params HuntingArea[] areas) => new(row, 0, 100 + row, "Entry", "Monster", 3, areas);
    private static readonly HuntingArea Field = new("Field", HuntingPlace.Field, 140, new Vector2(10, 10), 5);
    private static readonly HuntingArea High = new("High", HuntingPlace.Field, 141, new Vector2(10, 10), 40);
    private static readonly HuntingArea Duty = new("Duty", HuntingPlace.Duty);
    private static readonly HuntingArea Fate = new("Fate", HuntingPlace.Fate, 140, new Vector2(1, 1), 5);

    [Fact]
    public void Only_targets_in_a_field_the_job_can_hunt_are_taken()
    {
        var open = new[]
        {
            new HuntingMark(Target(1, Field), 0),
            new HuntingMark(Target(2, Duty), 0),
            new HuntingMark(Target(3, Fate), 1),
            new HuntingMark(Target(4, High), 0),
        };
        var list = HuntingPlan.Huntable(open, 1, 19, 20);
        Assert.Single(list);
        Assert.Equal(1u, list[0].Mark.Target.Row);
        Assert.Same(Field, list[0].Area);
    }

    [Fact]
    public void The_first_area_the_level_allows_is_chosen()
    {
        var target = Target(1, High, Field);
        Assert.Same(Field, HuntingPlan.Area(target, 1, 20));
        Assert.Same(High, HuntingPlan.Area(target, 1, 50));
    }

    [Fact]
    public void Without_a_combat_job_or_a_read_rank_nothing_is_huntable()
    {
        var open = new[] { new HuntingMark(Target(1, Field), 0) };
        Assert.Empty(HuntingPlan.Huntable(open, 1, 0, 20));
        Assert.Empty(HuntingPlan.Huntable(open, null, 19, 20));
    }

    [Fact]
    public void Entry_ids_keep_the_row_and_index()
    {
        Assert.Equal(4u * 7 + 2, HuntingPlan.EntryId(new HuntingTarget(7, 2, 1, "", "", 1, [])));
    }
}
