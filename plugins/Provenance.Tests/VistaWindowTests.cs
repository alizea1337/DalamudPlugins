using System;
using System.Collections;
using System.Collections.Generic;
using Provenance.Core.Logic.Timing;
using Provenance.Modules.Sightseeing.Logic;
using Xunit;

namespace Provenance.Tests;

public class VistaWindowTests
{
    private static DateTimeOffset Hour(int hour) => DateTimeOffset.UnixEpoch.AddSeconds(hour * Eorzea.RealSecondsPerHour);

    [Fact]
    public void OvernightVistaIncludesTheLastMinuteAndReopensTheNextEvening()
    {
        var vista = VistaWindow.FromSheet(1800, 459, 0, 0, []);
        Assert.NotNull(vista);
        var now = Hour(5).AddMilliseconds(-1);
        Assert.Equal(now, vista.Next([], now));
        Assert.Equal(Hour(18), vista.Next([], Hour(5)));
        Assert.Equal(Hour(18), vista.Next([], Hour(17).AddMilliseconds(123)));
        Assert.Equal(Hour(25), vista.Next([], Hour(25)));
    }

    [Fact]
    public void CategoryAllowsEitherSkyButSpecificWeatherOnlyAllowsItsOwnRow()
    {
        var clearOrFair = VistaWindow.FromSheet(800, 1159, 2, 1, [1, 2, 0, 0, 0])!;
        Assert.Equal([1u, 2u], clearOrFair.Skies);
        Assert.Equal(Hour(8), clearOrFair.Next([(1, 100)], Hour(8)));
        Assert.Equal(Hour(8), clearOrFair.Next([(2, 100)], Hour(8)));
        var rain = VistaWindow.FromSheet(500, 759, 7, 0, [])!;
        Assert.Null(rain.Next([(8, 100)], Hour(5)));
        Assert.Null(rain.Next([], Hour(5)));
        Assert.Equal(Hour(5), rain.Next([(7, 100)], Hour(4)));
    }

    [Fact]
    public void AWeatherChangeWithinAnOvernightWindowCanOpenIt()
    {
        var vista = VistaWindow.FromSheet(1800, 459, 3, 0, [])!;
        var before = Weather.Chance(Hour(23));
        var after = Weather.Chance(Hour(24));
        Assert.NotEqual(before, after);
        var rate = Math.Min(before, after) + 1;
        Assert.Equal(Hour(24), vista.Next([(before < after ? 1u : 3u, rate), (before < after ? 3u : 1u, 100 - rate)], Hour(23)));
    }

    [Fact]
    public void BadDataDoesNotBecomeAlwaysOpen()
    {
        Assert.Null(VistaWindow.FromSheet(830, 1159, 0, 0, []));
        Assert.Null(VistaWindow.FromSheet(800, 1158, 0, 0, []));
        Assert.Null(VistaWindow.FromSheet(800, 1159, 2, 1, []));
        Assert.Null(VistaWindow.FromSheet(800, 1159, 2, 1, [7, 8]));
        Assert.Equal(Hour(1), VistaWindow.FromSheet(0, 0, 0, 0, [])!.Next([], Hour(1)));
    }

    [Fact]
    public void ReusesAWeeksSearchUntilTheHourOrWeatherTableChanges()
    {
        var spot = VistaWindow.FromSheet(800, 1159, 7, 0, [])!;
        var table = new CountedTable();
        Assert.Null(spot.Next(table, Hour(7)));
        var reads = table.Reads;
        Assert.True(reads > 0);
        Assert.Null(spot.Next(table, Hour(8).AddSeconds(-1)));
        Assert.Equal(reads, table.Reads);
        Assert.Null(spot.Next(table, Hour(8)));
        Assert.True(table.Reads > reads);

        (uint, int)[] rain = [(7, 100)];
        Assert.Equal(Hour(8), spot.Next(rain, Hour(8)));
        Assert.Equal(Hour(8).AddSeconds(30), spot.Next(rain, Hour(8).AddSeconds(30)));
        Assert.Equal(Hour(8), spot.Next(rain, Hour(7))); // A clock correction.
    }

    // The table contains rain but the full 100 percent has already gone to another sky.
    private sealed class CountedTable : IReadOnlyList<(uint, int)>
    {
        public int Reads { get; private set; }
        public int Count => 2;
        public (uint, int) this[int index] => index == 0 ? (1u, 100) : (7u, 1);
        public IEnumerator<(uint, int)> GetEnumerator()
        {
            Reads++;
            yield return this[0];
            yield return this[1];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void WindowClosesWhenTheHourEndsOrTheWeatherIsNoLongerRight()
    {
        var vista = VistaWindow.FromSheet(1200, 1659, 7, 0, [])!;
        Assert.True(vista.IsOpen([(7, 100)], Hour(17).AddSeconds(-1)));
        Assert.False(vista.IsOpen([(7, 100)], Hour(17)));
        Assert.False(vista.IsOpen([(8, 100)], Hour(16)));
        Assert.False(vista.IsOpen([], Hour(16)));
    }
}
