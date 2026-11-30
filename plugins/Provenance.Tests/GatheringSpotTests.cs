using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public sealed class GatheringSpotTests
{
    private static readonly Vector3 QitariCamp = new(787, -45.9f, -218.6f);
    private static readonly GatheringSpot[] EggSpots =
    [
        new(33003, new(263.7f, -15.7f, 659.7f)),
        new(33004, new(235.4f, -17.5f, 645.3f)),
        new(33005, new(214.8f, -19.6f, 623.7f)),
        new(0, new(237.956f, QitariCamp.Y, 642.877f), 689),
    ];

    [Fact]
    public void From_the_Qitari_camp_each_known_egg_spawn_is_tried_before_scouting_the_quest_marker()
    {
        var search = new GatheringSpotSearch();

        foreach (var point in new uint[] { 33005, 33003, 33004, 0 })
        {
            var next = search.Remaining(EggSpots, QitariCamp).First();
            Assert.Equal(point, next.Point);
            search.Mark(next);
        }

        Assert.Empty(search.Remaining(EggSpots, QitariCamp));
    }

    [Fact]
    public void Searching_an_area_with_only_a_map_marker_can_finish_the_round()
    {
        GatheringSpot[] markerOnly = [EggSpots[^1]];
        var search = new GatheringSpotSearch();

        search.Mark(search.Remaining(markerOnly, QitariCamp).Single());
        Assert.Empty(search.Remaining(markerOnly, QitariCamp));

        search.Restart(markerOnly);
        Assert.Single(search.Remaining(markerOnly, QitariCamp));
    }

    [Fact]
    public void Separate_gathering_areas_can_use_the_same_unmapped_coordinates()
    {
        var first = EggSpots[^1];
        var second = new GatheringSpot(0, first.At, 690);
        var search = new GatheringSpotSearch();

        search.Mark(first);

        Assert.Equal(second, Assert.Single(search.Remaining([first, second], QitariCamp)));
    }

    [Fact]
    public void Known_spawns_keep_the_standing_height_and_a_map_marker_lets_travel_find_the_floor()
    {
        var stand = new Vector3(215.3f, -19.1f, 624.0f);
        Assert.Equal(stand.Y, EggSpots[2].ApproachHeight(stand));
        Assert.Equal(0f, EggSpots[2].ApproachHeight(Vector3.Zero));
        Assert.Null(EggSpots[^1].ApproachHeight(stand));
    }
}
