using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

/// <summary>Map status on the HUD, server bar and Navigation page.</summary>
public class NavMapProgressTests
{
    private static MapProgress Building(int done, int total, FlightState flight)
        => new(1, MapPhase.Building, done, total, flight);

    [Theory]
    [InlineData(MapPhase.Off)]
    [InlineData(MapPhase.Waiting)]
    [InlineData(MapPhase.Reading)]
    [InlineData(MapPhase.Building)]
    [InlineData(MapPhase.NotMapped)]
    [InlineData(MapPhase.Failed)]
    public void TheServerBarOnlyHasAnEntryForAReadyMap(MapPhase phase)
    {
        var progress = new MapProgress(1, phase, 100, 100, FlightState.NotHere);
        Assert.Null(progress.ServerBarText);
    }

    [Theory]
    [InlineData(MapPhase.Off)]
    [InlineData(MapPhase.Waiting)]
    [InlineData(MapPhase.Ready)]
    [InlineData(MapPhase.NotMapped)]
    [InlineData(MapPhase.Failed)]
    public void OnlyWorkInProgressAppearsAtTheTop(MapPhase phase)
    {
        var progress = new MapProgress(1, phase, 25, 100, FlightState.Building);
        Assert.Null(progress.LoadingLabel);
    }

    [Fact]
    public void LoadingFollowsTheCurrentStageAndDisappearsAsSoonAsTheMapIsReady()
    {
        var reading = new MapProgress(1, MapPhase.Reading, 0, 0, FlightState.Waiting);
        Assert.Equal("Loading assets…", reading.LoadingLabel);
        Assert.Equal("Building meshes…", Building(0, 0, FlightState.Waiting).LoadingLabel);
        Assert.Equal("Building meshes…", Building(20, 100, FlightState.NotHere).LoadingLabel);
        Assert.Equal("Building flight map…", Building(30, 100, FlightState.Building).LoadingLabel);
        Assert.Equal("Building meshes…", Building(75, 100, FlightState.Ready).LoadingLabel);

        var finalising = Building(100, 100, FlightState.NotHere);
        Assert.Equal(99, finalising.Percent);
        Assert.Equal("Finishing map…", finalising.LoadingLabel);
        Assert.Null(finalising.ServerBarText);
        var ready = finalising with { Phase = MapPhase.Ready };
        Assert.Null(ready.LoadingLabel);
        Assert.Equal("Map: Ready", ready.ServerBarText);
    }

    [Theory]
    [InlineData(MapPhase.Reading)]
    [InlineData(MapPhase.Building)]
    [InlineData(MapPhase.Ready)]
    public void NeitherIndicatorAppearsWithoutAZone(MapPhase phase)
    {
        var missing = new MapProgress(0, phase, 1, 2, FlightState.Waiting);
        Assert.Null(missing.LoadingLabel);
        Assert.Null(missing.ServerBarText);
    }

    /// <summary>The flight map is flown on before its small columns are made: for the player the zone is ready then, whatever is still being made.</summary>
    [Fact]
    public void AZoneThatCanBeWalkedAndFlownIsToldAsReady()
    {
        var usable = Building(100, 100, FlightState.Ready);
        Assert.Null(usable.LoadingLabel);
        Assert.Equal("Map: Ready", usable.ServerBarText);
        Assert.Equal("Map: Ready", usable.BarText);
        Assert.Equal(100, usable.Percent);
        Assert.Equal("Ready", usable.State);
        Assert.Equal("Ready", usable.Words);
        Assert.Equal(MapPhase.Building, usable.Phase);
    }

    [Theory]
    [InlineData(99, FlightState.Ready, "Building meshes…")]
    [InlineData(100, FlightState.Building, "Building flight map…")]
    [InlineData(100, FlightState.NotHere, "Finishing map…")]
    [InlineData(100, FlightState.Failed, "Finishing map…")]
    public void AZoneWithSomethingMissingIsStillToldAsBuilding(int done, FlightState flight, string label)
    {
        var progress = Building(done, 100, flight);
        Assert.Equal(label, progress.LoadingLabel);
        Assert.Null(progress.ServerBarText);
        Assert.InRange(progress.Percent, 1, 99);
    }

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
