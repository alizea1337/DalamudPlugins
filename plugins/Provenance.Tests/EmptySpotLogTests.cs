using System;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Diagnostics;
using Xunit;

namespace Provenance.Tests;

public class EmptySpotLogTests
{
    private static EmptySpotEvent Event(uint item = 5111, EmptyHow how = EmptyHow.Air, int nearby = 2) => new(
        how, 145, item, 321, new Vector3(10, 80, 20), new Vector3(11, 80, 21),
        [new Vector3(11, 80, 21), new Vector3(50, 80, 60)],
        Enumerable.Range(0, nearby).Select(i => new NearbyNode((uint)(7000 + i), 12.34f + i, i % 2 == 0)).ToList(),
        14.5, 2, (true, TimeSpan.FromSeconds(35)), "BTN", 90);

    [Fact]
    public void EmptyLogPrintsNothing() => Assert.Empty(new EmptySpotLog().Lines());

    [Fact]
    public void ClearForgetsEveryEvent()
    {
        var log = new EmptySpotLog();
        log.Add(Event());
        log.Clear();
        Assert.Equal(0, log.Count);
        Assert.Empty(log.Lines());
    }

    [Fact]
    public void KeepsTheLastEventsOldestFirst()
    {
        var log = new EmptySpotLog(3);
        for (uint i = 1; i <= 5; i++) log.Add(Event(item: i));
        var lines = log.Lines();
        Assert.Equal(3, lines.Count);
        Assert.Contains("item 3 ", lines[0]);
        Assert.Contains("item 5 ", lines[2]);
    }

    [Fact]
    public void LineHasTheEvidenceAndNoNames()
    {
        var line = EmptySpotLog.Format(Event());
        Assert.Equal("air territory 145 item 5111 base 321; me 10.0,80.0,20.0, spot 11.0,80.0,21.0"
            + " (known 11.0,80.0,21.0 50.0,80.0,60.0); near 7000@12.3t 7001@13.3x; eorzea 14:30, weather 2, window open 35s; BTN 90", line);
        Assert.Single(line.Split('\n'));
    }

    [Fact]
    public void ListsAreBounded()
    {
        var line = EmptySpotLog.Format(Event(nearby: 9));
        Assert.Equal(EmptySpotLog.MaxNearby, line.Split("near ")[1].Split(';')[0].Trim().Split(' ').Length);
    }

    [Fact]
    public void LandedWithoutWindowOrObjects()
    {
        var e = Event(how: EmptyHow.Landed, nearby: 0) with { Window = null };
        var line = EmptySpotLog.Format(e);
        Assert.StartsWith("landed ", line);
        Assert.Contains("near -;", line);
        Assert.Contains("window none", line);
    }
}
