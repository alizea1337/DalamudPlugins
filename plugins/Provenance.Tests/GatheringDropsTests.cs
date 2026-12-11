using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public sealed class GatheringDropsTests
{
    // Birch Log comes from one point of its node group in The Sea of Clouds (356); Birch Branch from the group's other points.
    private const uint BirchLog = 12579, BirchBranch = 12580, BirchGroup = 356;

    [Fact]
    public void An_item_dropped_at_a_group_is_left_out_while_its_node_isnt_in_view()
    {
        var drops = new GatheringDrops();
        drops.Drop(BirchLog, BirchGroup);

        Assert.True(drops.Blocks(BirchLog, BirchGroup, nodeInView: false));
        Assert.False(drops.Blocks(BirchBranch, BirchGroup, nodeInView: false));
    }

    [Fact]
    public void Its_node_seen_in_view_brings_a_dropped_item_back()
    {
        var drops = new GatheringDrops();
        drops.Drop(BirchLog, BirchGroup);

        Assert.False(drops.Blocks(BirchLog, BirchGroup, nodeInView: true));
    }

    [Fact]
    public void The_other_item_can_be_gathered_without_reopening_the_dropped_items_search()
    {
        var drops = new GatheringDrops();
        drops.Drop(BirchLog, BirchGroup);

        for (var visit = 0; visit < 3; visit++)
        {
            Assert.False(drops.Blocks(BirchBranch, BirchGroup, nodeInView: true));
            Assert.True(drops.Blocks(BirchLog, BirchGroup, nodeInView: false));
        }

        Assert.False(drops.Blocks(BirchLog, BirchGroup, nodeInView: true));
        Assert.True(drops.Blocks(BirchLog, BirchGroup, nodeInView: false));
        drops.Clear();
        Assert.False(drops.Blocks(BirchLog, BirchGroup, nodeInView: false));
    }
}
