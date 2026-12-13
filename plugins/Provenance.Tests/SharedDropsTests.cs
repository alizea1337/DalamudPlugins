using System.Linq;
using Provenance.Core.Logic.Combat;
using Xunit;

namespace Provenance.Tests;

public sealed class SharedDropsTests
{
    private sealed record Area(uint Monster, uint Zone, int Spawn = 1);
    private static readonly Area Dodo = new(393, 135), Fat = new(394, 138);
    private static readonly Area Other = new(20, 200);
    private static DropRoute<Area> Need(uint item, params Area[] spots) => new(item, new HuntGoal(1, (int)item), spots);

    [Fact]
    public void Fat_dodo_groups_egg_and_meat_without_combining_counts_or_losing_the_original_fallback()
    {
        var meat = Need(4760, Dodo, Fat);
        var egg = Need(4773, Fat);
        var ordered = SharedDrops.Prefer<Area>([meat, Need(7, Other), egg], s => s.Zone);
        Assert.Equal(new uint[] { 4760, 4773, 7 }, ordered.Select(o => o.Item));
        Assert.Equal(new[] { Fat, Dodo }, ordered[0].Spots);
        Assert.Equal(meat.Goal, ordered[0].Goal);
        Assert.Equal(egg.Goal, ordered[1].Goal);
        var visits = new HuntSpots(ordered[0].Spots.Count);
        Assert.Equal(1, visits.NextTrip(i => ordered[0].Spots[i] == Fat)?.Spot);
    }

    [Fact]
    public void Only_an_identical_eligible_spawn_counts_and_duplicates_are_not_extra_goals()
    {
        var first = Need(1, Dodo, Fat, Fat);
        var second = Need(1, Fat);
        var third = Need(2, Fat with { Zone = 141 }, Fat with { Spawn = 3 });
        Assert.Equal(new[] { first, second, third }, SharedDrops.Prefer<Area>([first, second, third], s => s.Zone));
    }

    [Fact]
    public void No_detour_to_another_zone_when_both_default_choices_are_already_together()
    {
        var first = Need(1, Dodo, Fat);
        var second = Need(2, new Area(10, Dodo.Zone), Fat);
        Assert.Equal(new[] { first, second }, SharedDrops.Prefer<Area>([first, second], s => s.Zone));
    }

    [Fact]
    public void Prefer_more_distinct_drops_then_the_existing_first_choices()
    {
        var a = Need(1, Dodo, Other, Fat);
        var b = Need(2, Other, Fat);
        var c = Need(3, Fat);
        Assert.All(SharedDrops.Prefer<Area>([a, b, c], s => s.Zone), row => Assert.Equal(Fat, row.Spots[0]));
        Assert.All(SharedDrops.Prefer<Area>([a, b], s => s.Zone), row => Assert.Equal(Other, row.Spots[0]));
    }
}
