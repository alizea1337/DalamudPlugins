using System.Linq;
using Provenance.Core.Logic.Combat;
using Xunit;

namespace Provenance.Tests;

public sealed class SharedDropsTests
{
    private sealed record Area(uint Monster, uint Zone, int Level = 1, int Spawn = 1);
    private static readonly Area Dodo = new(393, 135, 4), Fat = new(394, 138, 12);
    private static readonly Area Other = new(20, 200, 12);
    private static DropRoute<Area> Need(uint item, params Area[] spots) => new(item, new HuntGoal(1, (int)item), spots);

    [Fact]
    public void Fat_dodo_groups_egg_and_meat_without_combining_counts_or_losing_the_original_fallback()
    {
        var meat = Need(4760, Dodo, Fat);
        var egg = Need(4773, Fat);
        var ordered = SharedDrops.Prefer<Area>([meat, Need(7, Other), egg], s => s.Zone, s => s.Level);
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
        Assert.Equal(new[] { first, second, third }, SharedDrops.Prefer<Area>([first, second, third], s => s.Zone, s => s.Level));
    }

    [Fact]
    public void No_detour_to_another_zone_when_both_default_choices_are_already_together()
    {
        var first = Need(1, Dodo, Fat);
        var second = Need(2, new Area(10, Dodo.Zone, Fat.Level), Fat);
        Assert.Equal(new[] { first, second }, SharedDrops.Prefer<Area>([first, second], s => s.Zone, s => s.Level));
    }

    [Fact]
    public void Saving_a_trip_does_not_replace_both_defaults_with_a_higher_level_monster()
    {
        // The shared level 45 spawn for items 5494 and 5551 in mobs.json.
        var harder = new Area(112, 153, 45);
        var first = Need(5494, new Area(171, 153, 35), harder);
        var second = Need(5551, new Area(364, 135, 7), harder);
        var routes = SharedDrops.Prefer<Area>([first, second], s => s.Zone, s => s.Level);
        Assert.Equal(new[] { first.Spots[0], second.Spots[0] }, routes.Select(r => r.Spots[0]));
    }

    [Fact]
    public void Drops_from_one_zone_are_hunted_in_one_visit_in_the_order_the_zones_first_come_up()
    {
        // 0.60.0 log: four materials from zones 397, 398, 397 and 401, visited in exactly that order.
        DropRoute<Area> In(uint item, uint zone) => Need(item, new Area(item, zone, 50));
        var routes = SharedDrops.Prefer<Area>([In(1, 397), In(2, 398), In(3, 397), In(4, 401)], s => s.Zone, s => s.Level);
        Assert.Equal(new uint[] { 1, 3, 2, 4 }, routes.Select(r => r.Item));
    }

    [Fact]
    public void Prefer_more_distinct_drops_then_the_existing_first_choices()
    {
        var a = Need(1, Dodo, Other, Fat);
        var b = Need(2, Other, Fat);
        var c = Need(3, Fat);
        Assert.All(SharedDrops.Prefer<Area>([a, b, c], s => s.Zone, s => s.Level), row => Assert.Equal(Fat, row.Spots[0]));
        Assert.All(SharedDrops.Prefer<Area>([a, b], s => s.Zone, s => s.Level), row => Assert.Equal(Other, row.Spots[0]));
    }
}
