using System;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// 0.60.0 report: Hardsilver Ore comes from one of its group's six points in The Dravanian Hinterlands. The first visit used the node up,
/// the item was dropped two seconds later and every recipe that needed more of it was left out for the run.
/// </summary>
public sealed class NodeRevivalTests
{
    private const uint HardsilverOre = 12535, Group = 353, Own = 31352;
    private static readonly DateTime Now = DateTime.UnixEpoch;

    // The group's other points in nodes.json: two with one spot, three with three.
    private static readonly GatheringSpot[] Others =
    [
        Spot(31353, 240, 153), Spot(31353, 290, 128), Spot(31353, 262, 160),
        Spot(31354, 32, 174),
        Spot(31355, 20, 200), Spot(31355, 60, 190), Spot(31355, 10, 150),
        Spot(31356, 120, 31),
        Spot(31357, 130, 10), Spot(31357, 100, 50), Spot(31357, 150, 40),
    ];

    private static GatheringSpot Spot(uint point, float x, float z) => new(point, new Vector3(x, 70, z));

    private static NodeRevival Begun()
    {
        var revival = new NodeRevival();
        Assert.True(revival.Begin(HardsilverOre, Group, Others, Now));
        return revival;
    }

    [Fact]
    public void A_used_up_node_sends_the_run_to_the_groups_other_points()
    {
        var revival = Begun();

        Assert.True(revival.Working(HardsilverOre, Group, Now));
        Assert.False(revival.Working(HardsilverOre, 356, Now));
        Assert.False(revival.Working(5121, Group, Now)); // another item of the group is gathered as ever
    }

    [Fact]
    public void Four_other_nodes_used_up_are_enough_to_look_at_its_own_spot_again()
    {
        var revival = Begun();
        foreach (var point in new uint[] { 31353, 31354, 31355 }) revival.UsedUp(Group, point);
        Assert.True(revival.Working(HardsilverOre, Group, Now));

        revival.UsedUp(Group, 31356);

        Assert.False(revival.Working(HardsilverOre, Group, Now));
    }

    [Fact]
    public void A_small_group_is_done_once_every_other_point_was_used_up()
    {
        var revival = new NodeRevival();
        Assert.True(revival.Begin(HardsilverOre, Group, Others.Where(s => s.Point is 31353 or 31354).ToList(), Now));
        revival.UsedUp(Group, 31353);
        Assert.True(revival.Working(HardsilverOre, Group, Now));

        revival.UsedUp(Group, 31354);

        Assert.False(revival.Working(HardsilverOre, Group, Now));
    }

    [Fact]
    public void Nodes_of_another_group_dont_count()
    {
        var revival = Begun();
        foreach (var point in new uint[] { 1, 2, 3, 4, 5 }) revival.UsedUp(356, point);

        Assert.True(revival.Working(HardsilverOre, Group, Now));
    }

    [Fact]
    public void It_is_tried_once_until_the_items_own_node_is_opened_again()
    {
        var revival = Begun();
        revival.End();
        Assert.False(revival.Working(HardsilverOre, Group, Now));
        Assert.False(revival.Begin(HardsilverOre, Group, Others, Now)); // it didn't come back: the item is dropped as before

        revival.NodeFound(HardsilverOre, Group);

        Assert.True(revival.Begin(HardsilverOre, Group, Others, Now));
    }

    [Fact]
    public void It_ends_by_itself_after_its_time()
    {
        var revival = Begun();

        Assert.True(revival.Working(HardsilverOre, Group, Now + NodeRevival.Limit - TimeSpan.FromSeconds(1)));
        Assert.False(revival.Working(HardsilverOre, Group, Now + NodeRevival.Limit));
    }

    [Fact]
    public void A_group_without_other_known_spots_cant_be_worked()
    {
        var revival = new NodeRevival();

        Assert.False(revival.Begin(HardsilverOre, Group, [], Now));
        Assert.False(revival.Working(HardsilverOre, Group, Now));
    }

    [Fact]
    public void A_new_run_starts_afresh()
    {
        var revival = Begun();
        revival.Clear();

        Assert.False(revival.Working(HardsilverOre, Group, Now));
        Assert.True(revival.Begin(HardsilverOre, Group, Others, Now));
    }

    [Fact]
    public void What_is_gathered_only_to_bring_the_node_back_takes_no_new_bag_slot_when_it_can()
    {
        const uint Crystal = 10, Held = 5121, New = 5117;
        bool InBags(uint item) => item == Held;

        Assert.Equal(Crystal, NodeRevival.Filler([New, Held, Crystal], i => i == Crystal, InBags, roomForNew: true));
        Assert.Equal(Held, NodeRevival.Filler([New, Held], i => i == Crystal, InBags, roomForNew: true));
        Assert.Equal(New, NodeRevival.Filler([New], i => i == Crystal, InBags, roomForNew: true));
        Assert.Equal(0u, NodeRevival.Filler([New], i => i == Crystal, InBags, roomForNew: false));
        Assert.Equal(0u, NodeRevival.Filler([], i => i == Crystal, InBags, roomForNew: true));
    }
}
