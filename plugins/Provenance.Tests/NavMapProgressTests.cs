using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

/// <summary>How far the zone's map has got, as the server bar and the Navigation page say it.</summary>
public class NavMapProgressTests
{
    private static MapProgress Building(int done, int total, FlightState flight)
        => new(1, MapPhase.Building, done, total, flight);

    [Fact]
    public void WithoutAFlightMapThePercentIsTheTilesBuilt()
    {
        Assert.Equal(40, Building(40, 100, FlightState.NotHere).Percent);
        Assert.Equal("Map: 40%", Building(40, 100, FlightState.NotHere).BarText);
    }

    [Fact]
    public void TheFlightMapCountsForAQuarterOfTheTilesOnTop()
    {
        // 100 tiles and the flight map worth 25: all tiles built, flight map not yet = 100 of 125.
        Assert.Equal(80, Building(100, 100, FlightState.Building).Percent);
        Assert.Equal(80, Building(100, 100, FlightState.Waiting).Percent);
    }

    [Fact]
    public void AHundredPercentOnlyOnceTheMapIsReady()
    {
        Assert.Equal(99, Building(1999, 2000, FlightState.NotHere).Percent);
        Assert.Equal(99, Building(2000, 2000, FlightState.NotHere).Percent);
        var ready = new MapProgress(1, MapPhase.Ready, 2000, 2000, FlightState.Ready);
        Assert.Equal(100, ready.Percent);
        Assert.Equal("Map: Ready", ready.BarText);
    }

    [Fact]
    public void NoTilesYetIsNoughtPercent()
    {
        Assert.Equal(0, Building(0, 0, FlightState.Waiting).Percent);
        Assert.Equal(0, new MapProgress(1, MapPhase.Reading, 0, 0, FlightState.Waiting).Percent);
        Assert.Equal("Map: 0%", new MapProgress(1, MapPhase.Reading, 0, 0, FlightState.Waiting).BarText);
    }

    [Fact]
    public void OffAndNotMappedShowADash()
    {
        Assert.Equal("Map: —", MapProgress.Off.BarText);
        Assert.Equal("Map: —", new MapProgress(1, MapPhase.NotMapped, 0, 0, FlightState.NotHere).BarText);
        Assert.Equal("Map: —", new MapProgress(1, MapPhase.Failed, 0, 0, FlightState.NotHere).BarText);
    }

    [Theory]
    [InlineData(MapPhase.Off, FlightState.NotHere, 0, 0, "Off")]
    [InlineData(MapPhase.Waiting, FlightState.Waiting, 0, 0, "Waiting for the zone to load")]
    [InlineData(MapPhase.Reading, FlightState.Waiting, 0, 0, "Reading the zone")]
    [InlineData(MapPhase.Building, FlightState.Waiting, 50, 100, "Building, 40%")]
    [InlineData(MapPhase.Building, FlightState.NotHere, 50, 100, "Building, 50%; no flight here")]
    [InlineData(MapPhase.Ready, FlightState.Ready, 100, 100, "Ready")]
    [InlineData(MapPhase.Ready, FlightState.NotHere, 100, 100, "Ready; no flight here")]
    [InlineData(MapPhase.Ready, FlightState.Failed, 100, 100, "Ready on the ground; the flight map failed")]
    [InlineData(MapPhase.NotMapped, FlightState.NotHere, 0, 0, "Not mapped")]
    [InlineData(MapPhase.Failed, FlightState.NotHere, 0, 0, "Couldn't be mapped")]
    public void ThePageSaysTheStateInPlainWords(MapPhase phase, FlightState flight, int done, int total, string words)
        => Assert.Equal(words, new MapProgress(1, phase, done, total, flight).Words);

    [Theory]
    [InlineData(MapPhase.Off, "Off")]
    [InlineData(MapPhase.Waiting, "Waiting for the zone to load")]
    [InlineData(MapPhase.Reading, "Reading the zone")]
    [InlineData(MapPhase.Building, "Building")]
    [InlineData(MapPhase.Ready, "Ready")]
    [InlineData(MapPhase.NotMapped, "Not mapped")]
    [InlineData(MapPhase.Failed, "Couldn't be mapped")]
    public void TheStateInAWordStartsTheFullWords(MapPhase phase, string state)
    {
        var progress = new MapProgress(1, phase, 1, 2, FlightState.Ready);
        Assert.Equal(state, progress.State);
        Assert.StartsWith(state, progress.Words);
    }
}
