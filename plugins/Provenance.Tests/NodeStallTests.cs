using System;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

/// <summary>A node whose window stays open while nothing on it changes: clicks the game refuses, or a collectable window that never fills in.</summary>
public sealed class NodeStallTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;

    [Fact]
    public void A_node_that_shows_no_change_for_long_enough_is_stuck()
    {
        var stall = new NodeStall();

        Assert.False(stall.Stuck(4, 0, Now));
        Assert.False(stall.Stuck(4, 0, Now + NodeStall.Limit - TimeSpan.FromSeconds(1)));
        Assert.True(stall.Stuck(4, 0, Now + NodeStall.Limit));
    }

    [Theory]
    [InlineData(3, 0)] // a gather was used up
    [InlineData(5, 0)] // one was given back
    [InlineData(4, 200)] // a collectable got better
    public void Any_change_on_the_node_starts_the_time_afresh(int integrity, int collectability)
    {
        var stall = new NodeStall();
        stall.Stuck(4, 0, Now);
        var changed = Now + NodeStall.Limit - TimeSpan.FromSeconds(1);

        Assert.False(stall.Stuck(integrity, collectability, changed));
        Assert.False(stall.Stuck(integrity, collectability, changed + NodeStall.Limit - TimeSpan.FromSeconds(1)));
        Assert.True(stall.Stuck(integrity, collectability, changed + NodeStall.Limit));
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
