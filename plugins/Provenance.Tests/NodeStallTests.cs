using System;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

/// <summary>A node whose window stays open while nothing on it changes: clicks the game refuses, or a collectable window that never fills in.</summary>
public sealed class NodeStallTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;

    /// <summary>Looks at an unchanged node once a second for this long, both ends included.</summary>
    private static bool StuckAfter(NodeStall stall, int integrity, int collectability, DateTime from, TimeSpan time)
    {
        var stuck = false;
        for (var at = from; at <= from + time; at = at.AddSeconds(1)) stuck = stall.Stuck(integrity, collectability, at);
        return stuck;
    }

    [Fact]
    public void A_node_that_shows_no_change_for_long_enough_is_stuck()
    {
        var stall = new NodeStall();

        Assert.False(StuckAfter(stall, 4, 0, Now, NodeStall.Limit - TimeSpan.FromSeconds(1)));
        Assert.True(stall.Stuck(4, 0, Now + NodeStall.Limit));
    }

    [Theory]
    [InlineData(3, 0)] // a gather was used up
    [InlineData(5, 0)] // one was given back
    [InlineData(4, 200)] // a collectable got better
    public void Any_change_on_the_node_starts_the_time_afresh(int integrity, int collectability)
    {
        var stall = new NodeStall();
        var changed = Now + NodeStall.Limit - TimeSpan.FromSeconds(1);
        StuckAfter(stall, 4, 0, Now, changed - Now - TimeSpan.FromSeconds(1));

        Assert.False(StuckAfter(stall, integrity, collectability, changed, NodeStall.Limit - TimeSpan.FromSeconds(1)));
        Assert.True(stall.Stuck(integrity, collectability, changed + NodeStall.Limit));
    }

    [Fact]
    public void A_long_time_in_which_nobody_looked_at_the_node_hardly_counts()
    {
        var stall = new NodeStall();
        stall.Stuck(4, 0, Now);
        var back = Now + NodeStall.Limit; // the game was busy, or the rotation was being worked out

        Assert.False(StuckAfter(stall, 4, 0, back, NodeStall.Limit - TimeSpan.FromSeconds(5)));
        Assert.True(stall.Stuck(4, 0, back + NodeStall.Limit));
    }

    /// <summary>A game that is only ever calm for a moment: the node is as stuck, it takes a little longer to tell.</summary>
    [Fact]
    public void A_node_seen_only_now_and_then_is_stuck_too()
    {
        var stall = new NodeStall();
        var at = Now;
        while (!stall.Stuck(4, 0, at) && at < Now + TimeSpan.FromMinutes(5)) at = at.AddSeconds(4);

        Assert.InRange(at - Now, NodeStall.Limit, NodeStall.Limit * 1.5);
    }

    [Fact]
    public void The_next_node_and_a_resume_start_afresh()
    {
        var stall = new NodeStall();
        stall.Stuck(4, 0, Now);
        stall.Reset();

        Assert.False(stall.Stuck(4, 0, Now + NodeStall.Limit));
    }
}
