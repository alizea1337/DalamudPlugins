using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

/// <summary>The order a zone's tiles are built in: round the character first, then outwards; tiles a question waits for before all.</summary>
public class NavTileQueueTests
{
    private static List<TileCoord> Square(int from, int to)
    {
        var all = new List<TileCoord>();
        for (var z = from; z <= to; z++)
            for (var x = from; x <= to; x++)
                all.Add(new TileCoord(x, z));
        return all;
    }

    private static List<TileCoord> Drain(TileQueue queue)
    {
        var taken = new List<TileCoord>();
        while (queue.TryTake(out var tile)) taken.Add(tile);
        return taken;
    }

    [Fact]
    public void TheTileUnderTheCharacterComesFirstThenTheRingRoundIt()
    {
        var queue = new TileQueue(Square(-5, 5), new TileCoord(2, -1));
        var taken = Drain(queue);
        Assert.Equal(121, taken.Count);
        Assert.Equal(new TileCoord(2, -1), taken[0]);
        // The eight round it before anything two away.
        var ring = taken.Skip(1).Take(8).ToHashSet();
        Assert.Equal(8, ring.Count);
        Assert.All(ring, t => Assert.True(System.Math.Max(System.Math.Abs(t.X - 2), System.Math.Abs(t.Z + 1)) == 1, $"{t} is not next to (2, -1)"));
    }

    [Fact]
    public void EveryTileIsTakenOnce()
    {
        var all = Square(0, 9);
        var queue = new TileQueue(all, new TileCoord(0, 0));
        queue.Focus(new TileCoord(9, 9));
        queue.Urgent(new[] { new TileCoord(5, 5), new TileCoord(5, 5) });
        var taken = Drain(queue);
        Assert.Equal(all.OrderBy(t => (t.Z, t.X)), taken.OrderBy(t => (t.Z, t.X)));
    }

    [Fact]
    public void WhenTheCharacterMovesTheRestFollowsTheNewPlace()
    {
        var queue = new TileQueue(Square(0, 20), new TileCoord(0, 0));
        Assert.True(queue.TryTake(out var first));
        Assert.Equal(new TileCoord(0, 0), first);
        queue.Focus(new TileCoord(20, 20));
        Assert.True(queue.TryTake(out var next));
        Assert.Equal(new TileCoord(20, 20), next);
    }

    [Fact]
    public void TilesAQuestionWaitsForJumpTheQueueInTheOrderAsked()
    {
        var queue = new TileQueue(Square(0, 20), new TileCoord(0, 0));
        queue.Urgent(new[] { new TileCoord(15, 3), new TileCoord(7, 7) });
        Assert.True(queue.TryTake(out var a));
        Assert.True(queue.TryTake(out var b));
        Assert.True(queue.TryTake(out var c));
        Assert.Equal(new TileCoord(15, 3), a);
        Assert.Equal(new TileCoord(7, 7), b);
        Assert.Equal(new TileCoord(0, 0), c);
    }

    [Fact]
    public void RepeatedCorridorPollsDoNotGrowTheUrgentQueue()
    {
        var corridor = Square(1, 8).ToArray();
        var here = new TileCoord(0, 0);
        var queue = new TileQueue(corridor.Append(here), here);
        queue.Urgent(corridor);
        var before = System.GC.GetAllocatedBytesForCurrentThread();
        for (var poll = 0; poll < 128; poll++) queue.Urgent(corridor);
        // Allow for enumeration on each poll. Queuing 128 extra copies of the corridor alone needs 64 KiB.
        Assert.True(System.GC.GetAllocatedBytesForCurrentThread() - before < 32 * 1024);
        Assert.Equal(corridor.Append(here), Drain(queue));
    }

    [Fact]
    public void AnUrgentTileThatIsNotPendingIsLeftAlone()
    {
        var queue = new TileQueue(new[] { new TileCoord(0, 0), new TileCoord(1, 0) }, new TileCoord(0, 0));
        Assert.True(queue.TryTake(out _));
        // Already taken, and not part of the zone: neither comes back.
        queue.Urgent(new[] { new TileCoord(0, 0), new TileCoord(40, 40) });
        Assert.Equal(new[] { new TileCoord(1, 0) }, Drain(queue));
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void TheNearTilesAreThoseWithinTheRadiusThatTheZoneHas()
    {
        var zone = Square(0, 9);
        var near = TileQueue.Near(zone, new TileCoord(0, 0), 2);
        Assert.Equal(9, near.Count);
        Assert.Contains(new TileCoord(2, 2), near);
        Assert.DoesNotContain(new TileCoord(3, 0), near);
    }
}
