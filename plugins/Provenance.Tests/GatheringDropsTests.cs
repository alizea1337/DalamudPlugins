using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public sealed class GatheringDropsTests
{
    // Birch Log comes from one point of its node group in The Sea of Clouds (356); Birch Branch from the group's other points.
    private const uint BirchLog = 12579, BirchBranch = 12580, BirchGroup = 356, OtherGroup = 357;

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
    public void Gathering_the_groups_other_items_moves_its_node_and_brings_the_dropped_item_back()
    {
        // Ordered Birch Log and Birch Branch: Birch Log dropped, then gathering Birch Branch moves the group's node, maybe onto
        // Birch Log's point; another group's node changes nothing.
        var drops = new GatheringDrops();
        drops.Drop(BirchLog, BirchGroup);

        Assert.Empty(drops.GroupGathered(OtherGroup));
        Assert.True(drops.Blocks(BirchLog, BirchGroup, nodeInView: false));

        Assert.Equal([BirchLog], drops.GroupGathered(BirchGroup));
        Assert.False(drops.Blocks(BirchLog, BirchGroup, nodeInView: false));
    }
}
