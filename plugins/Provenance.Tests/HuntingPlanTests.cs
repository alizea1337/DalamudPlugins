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
    public void The_nearer_eligible_field_wins_within_the_same_zone()
    {
        var close = Field with { Position = new Vector2(90, 90) };
        var high = High with { Territory = Field.Territory, Position = new Vector2(99, 99) };
        var target = Target(10, Field, high, close, Duty, Fate);
        Assert.Same(close, HuntingPlan.Area(target, 1, 20, _ => true, 140, new Vector2(100, 100)));
        Assert.Same(Field, HuntingPlan.Area(target, 1, 20, _ => true, 140, Vector2.Zero));
    }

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

    private static readonly HuntingArea Second = Field with { Name = "Second", Territory = 148 };
    private static readonly HuntingArea Third = Field with { Name = "Third", Territory = 141 };

    [Fact]
    public void Of_several_areas_the_zone_the_character_is_in_comes_first_then_the_first_it_can_reach()
    {
        var target = Target(1, High, Field, Second, Third);
        Assert.Same(Second, HuntingPlan.Area(target, 1, 20, _ => true, here: 148));
        Assert.Same(Second, HuntingPlan.Area(target, 1, 20, zone => zone != 140, here: 153));
        Assert.Same(Field, HuntingPlan.Area(target, 1, 20, _ => true, here: 153));
        // Too high a level for the area in the zone at hand: not taken for being near.
        Assert.Same(Field, HuntingPlan.Area(Target(1, High, Field), 1, 20, _ => true, here: 141));
        // None in reach: still the first, so the trip says what is in the way.
        Assert.Same(Field, HuntingPlan.Area(target, 1, 20, _ => false, here: 153));

        var list = HuntingPlan.Huntable([new HuntingMark(target, 0)], 1, 19, 20, zone => zone == 141, here: 153);
        Assert.Same(Third, Assert.Single(list).Area);
    }

    [Fact]
    public void Targets_in_the_zone_at_hand_go_before_a_trip_elsewhere()
    {
        Assert.True(HuntingPlan.TripCost(Field, here: 140) < HuntingPlan.TripCost(Second, here: 140));
        Assert.Equal(HuntingPlan.TripCost(Second, here: 140), HuntingPlan.TripCost(Third, here: 140)); // then the log's order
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

    /// <summary>The pin at (10, 10) in zone 140, level 5; its own circle is 24 wide.</summary>
    [Fact]
    public void Areas_further_off_in_the_pins_zone_are_searched_too_nearest_to_the_pin_first()
    {
        HuntingSpawn far = new(140, new(310, 10), 40, 3), near = new(140, new(10, 110), 15, 5);
        Assert.Equal([near, far], HuntingPlan.Further(Field, [far, near]));
    }

    [Fact]
    public void Another_zone_a_higher_or_unknown_level_and_the_pins_own_area_are_left_out()
    {
        Assert.Empty(HuntingPlan.Further(Field, [
            new(141, new(310, 10), 40, 5), // another zone
            new(140, new(310, 10), 40, 6), // above the pin's level
            new(140, new(310, 10), 40, 0), // level unknown
            new(140, new(74, 10), 40, 5), // 64 yalms off, 40 + 24 wide: the pin's search covers it
        ]));
        Assert.Single(HuntingPlan.Further(Field, [new(140, new(75, 10), 40, 5)]));
        Assert.Empty(HuntingPlan.Further(Field, []));
    }
}
