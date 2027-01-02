using System.Collections.Generic;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Which node the gatherer goes to next: timed nodes first (short windows), then one in view, then this zone, then the
/// cheapest teleport. A scrip round gathers several kinds by Miner and Botanist, so on a tie the node of the job the
/// character already is wins (a gearset change is a few seconds, but needless).
/// </summary>
public class NodeChoiceTests
{
    [Fact]
    public void WithNoNodeHeadedForYetTheNearestIsTaken()
        => Assert.Equal(2u, NodeChoice.HeadFor(null, [(1, 80f), (2, 40f)], yalmsPerSecond: 20));

    [Theory]
    [InlineData(80f, 78f, 1u)] // about as near: no turning
    [InlineData(90f, 40f, 1u)] // 2.5 s in flight
    [InlineData(100f, 35f, 2u)] // 3.25 s
    public void AnotherNodeIsOnlyTurnedToWhenItSavesAFewSeconds(float headedFor, float other, uint expected)
        => Assert.Equal(expected, NodeChoice.HeadFor(1, [(1, headedFor), (2, other)], yalmsPerSecond: 20));

    [Fact]
    public void OnFootAShorterLeadIsAlreadyWorthIt()
        => Assert.Equal(2u, NodeChoice.HeadFor(1, [(1, 60f), (2, 40f)], yalmsPerSecond: 6));

    [Fact]
    public void ANodeGoneGatheredOrPutAsideIsLeftForTheNearestOfTheRest()
    {
        // The one headed for is no longer among the nodes that can be opened.
        Assert.Equal(3u, NodeChoice.HeadFor(1, [(2, 90f), (3, 70f)], yalmsPerSecond: 20));
        Assert.Equal(0u, NodeChoice.HeadFor(1, [], yalmsPerSecond: 20));
    }

    [Fact]
    public void Try_recorded_shared_spots_first_but_fall_back_after_they_are_exhausted()
    {
        var single = new GatheringSpot(1, default);
        var shared = new GatheringSpot(2, default);
        Assert.Equal(shared, Assert.Single(NodeChoice.PreferShared([single, shared], new() { [2] = 2 })));
        Assert.Equal(single, Assert.Single(NodeChoice.PreferShared([single], new() { [2] = 2 })));
        Assert.Equal(single, Assert.Single(NodeChoice.PreferShared([single], [])));
    }

    [Fact]
    public void A_discovery_hint_only_breaks_ties_at_an_eligible_point()
    {
        GatherPoint Point(uint id) => new(id, 1, 134, 16, 5, false, 0, 0, 0, false);
        var target = new GatherTarget(10, Supply.Gather, 1, 1);
        var pick = NodeChoice.Pick([(target, Point(1), 0), (target, Point(2), 0)], preferredPoint: 2);
        Assert.Equal(2u, pick?.Point.PointId);
        Assert.Equal(2, pick!.Value.Shared[2]);
        var missing = NodeChoice.Pick([(target, Point(1), 0)], preferredPoint: 2);
        Assert.False(missing!.Value.Shared.ContainsKey(2));
        Assert.Equal(1u, NodeChoice.Pick([(target, Point(1), 0), (target, Point(2), 1)], preferredPoint: 2)?.Point.PointId);
    }

    [Fact]
    public void The_three_material_point_beats_a_sibling_with_only_two()
    {
        GatherPoint Point(uint id) => new(id, 1, 134, 16, 5, false, 0, 0, 0, false);
        var ore = new GatherTarget(10, Supply.Gather, 1, 1);
        var sand = new GatherTarget(20, Supply.Gather, 1, 1);
        var stone = new GatherTarget(30, Supply.Gather, 1, 1);
        var pick = NodeChoice.Pick([(ore, Point(1), 0), (ore, Point(2), 0), (sand, Point(1), 0),
            (sand, Point(2), 0), (stone, Point(2), 0), (stone, Point(3), 0)]);
        Assert.Equal(2u, pick?.Point.PointId);
        var open = NodeChoice.PreferShared([new(1, default), new(2, default)], pick!.Value.Shared);
        Assert.Equal(2u, Assert.Single(open).Point);
    }

    [Fact]
    public void On_equal_routes_pick_a_point_with_two_different_needed_items()
    {
        GatherPoint Point(uint id) => new(id, 1, 134, 16, 5, false, 0, 0, 0, false);
        var ore = new GatherTarget(10, Supply.Gather, 1, 1);
        var sand = new GatherTarget(20, Supply.Gather, 1, 1);
        var best = NodeChoice.Pick([(ore, Point(1), 0), (ore, Point(1), 0), (ore, Point(2), 0), (sand, Point(2), 0)]);
        Assert.Equal(2u, best?.Point.PointId);
        // The worker visits sibling points for its primary item. Sand keeps it on point 2.
        Assert.Equal(sand, best?.Target);
        var overlapping = NodeChoice.Pick([(ore, Point(1), 0), (ore, Point(2), 0), (sand, Point(2), 0), (sand, Point(3), 0)]);
        Assert.Equal(ore, overlapping?.Target);
        Assert.Equal(2, overlapping!.Value.Shared[2]);
        Assert.Equal(1, overlapping.Value.Shared[1]);
        Assert.Equal(ore, NodeChoice.Pick([(ore, Point(2), 0), (sand, Point(2), 0)])?.Target);
        Assert.Equal(1u, NodeChoice.Pick([(ore, Point(1), 0), (ore, Point(2), 1), (sand, Point(2), 1)])?.Point.PointId);
        Assert.Null(NodeChoice.Pick([]));
    }

    [Fact]
    public void The_job_already_on_wins_only_a_tie()
    {
        Assert.True(NodeChoice.Score(timed: false, teleportCost: 0, inView: null, sameJob: true)
                    < NodeChoice.Score(timed: false, teleportCost: 0, inView: null, sameJob: false));
        // A gil of teleport cost still counts for more than changing job.
        Assert.True(NodeChoice.Score(false, 0, null, sameJob: false) < NodeChoice.Score(false, 1, null, sameJob: true));
    }

    [Fact]
    public void Opening_exactly_at_the_boundary_is_already_too_late_for_this_node()
    {
        var left = System.TimeSpan.FromSeconds(NodeChoice.OpeningSeconds);
        Assert.True(NodeChoice.ClosesFirst(left, teleport: false, yalms: 0));
        Assert.False(NodeChoice.ClosesFirst(left.Add(System.TimeSpan.FromTicks(1)), teleport: false, yalms: 0));
    }

    [Fact]
    public void A_timed_node_that_closes_before_the_trip_ends_comes_after_everything_else()
    {
        var second = System.TimeSpan.FromSeconds(1);
        // Sixteen seconds left and a teleport away: closed on arrival. Two minutes left: worth it.
        Assert.True(NodeChoice.ClosesFirst(16 * second, teleport: true, yalms: 200));
        Assert.False(NodeChoice.ClosesFirst(120 * second, teleport: true, yalms: 200));
        // In this zone, a short flight away.
        Assert.False(NodeChoice.ClosesFirst(16 * second, teleport: false, yalms: 100));
        Assert.True(NodeChoice.ClosesFirst(16 * second, teleport: false, yalms: 600));

        var closing = NodeChoice.Score(timed: true, 0, null, sameJob: true, closesFirst: true);
        Assert.True(NodeChoice.Score(timed: false, 5000, null, sameJob: false) < closing);
        Assert.True(NodeChoice.Score(timed: true, 5000, null, sameJob: false) < closing);
    }

    [Fact]
    public void Timed_nodes_and_nodes_in_view_still_come_first()
    {
        Assert.True(NodeChoice.Score(timed: true, 5000, null, sameJob: false) < NodeChoice.Score(false, 0, null, sameJob: true));
        Assert.True(NodeChoice.Score(false, 0, inView: 30, sameJob: false) < NodeChoice.Score(false, 0, null, sameJob: true));
        Assert.True(NodeChoice.Score(false, 0, inView: 10, sameJob: false) < NodeChoice.Score(false, 0, inView: 30, sameJob: false));
        Assert.True(NodeChoice.Score(true, 0, null, false) < NodeChoice.Score(false, 0, inView: 1, sameJob: true));
    }

    [Fact]
    public void TheZoneAfterThisItemIsTheOneChosenNextUnlessSomethingIsStillGatheredHere()
    {
        GatherPoint In(uint zone, uint id) => new(id, id, zone, 16, 5, false, 0, 0, 0, false);
        var ore = new GatherTarget(10, Supply.Gather, 1, 1);
        var sand = new GatherTarget(20, Supply.Gather, 1, 1);
        var stone = new GatherTarget(30, Supply.Gather, 1, 1);
        List<(GatherTarget, GatherPoint, long)> choice = [(ore, In(134, 1), 0), (sand, In(135, 2), 300), (stone, In(136, 3), 200)];

        Assert.Equal(136u, NodeChoice.NextZone(choice, item: 10, here: 134, _ => 1));
        Assert.Equal(135u, NodeChoice.NextZone(choice, item: 10, here: 134, t => t.ItemId == 30 ? 0 : 1));
        Assert.Null(NodeChoice.NextZone(choice, item: 10, here: 134, t => t.ItemId == 10 ? 1 : 0));
        choice.Add((stone, In(134, 4), 900));
        Assert.Null(NodeChoice.NextZone(choice, item: 10, here: 134, _ => 1));
    }
}
