using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

/// <summary>Short re-reads of a zone show neither the loading card nor an empty server bar.</summary>
public sealed class MapWorkWaitTests
{
    private static MapProgress At(MapPhase phase, uint territory = 1) => new(territory, phase, 1, 2, FlightState.NotHere);

    [Fact]
    public void WorkOfAFewFramesNeverShows()
    {
        var wait = new MapWorkWait();
        Assert.False(wait.Lasted(At(MapPhase.Reading), 10.00));
        Assert.False(wait.Lasted(At(MapPhase.Building), 10.05));
        Assert.False(wait.Lasted(At(MapPhase.Ready), 10.06));
    }

    [Fact]
    public void WorkShowsOnceItHasLastedHalfASecondAndHidesAtOnce()
    {
        var wait = new MapWorkWait();
        Assert.False(wait.Lasted(At(MapPhase.Reading), 10.0));
        Assert.False(wait.Lasted(At(MapPhase.Building), 10.4));
        Assert.True(wait.Lasted(At(MapPhase.Building), 10.5));
        Assert.False(wait.Lasted(At(MapPhase.Ready), 10.6));
    }

    [Fact]
    public void AStopOrAnotherZoneStartsTheWaitAgain()
    {
        var wait = new MapWorkWait();
        wait.Lasted(At(MapPhase.Building), 10.0);
        wait.Lasted(At(MapPhase.Ready), 10.3);
        Assert.False(wait.Lasted(At(MapPhase.Building), 10.6));
        Assert.True(wait.Lasted(At(MapPhase.Building), 11.1));
        Assert.False(wait.Lasted(At(MapPhase.Building, territory: 2), 11.2));
        Assert.True(wait.Lasted(At(MapPhase.Building, territory: 2), 11.7));
    }

    [Theory]
    [InlineData(MapPhase.Reading, 1u, 0.1, true)]
    [InlineData(MapPhase.Building, 1u, 0.1, true)]
    [InlineData(MapPhase.Building, 1u, 0.6, false)]
    [InlineData(MapPhase.Building, 2u, 0.1, false)]
    [InlineData(MapPhase.Waiting, 1u, 0.1, false)]
    [InlineData(MapPhase.Off, 1u, 0.1, false)]
    [InlineData(MapPhase.NotMapped, 1u, 0.1, false)]
    [InlineData(MapPhase.Failed, 1u, 0.1, false)]
    public void TheReadyEntryStaysOnlyThroughShortWorkInItsOwnZone(MapPhase phase, uint territory, double after, bool stays)
    {
        var wait = new MapWorkWait();
        wait.Lasted(At(phase, territory), 10);
        Assert.Equal(stays, wait.KeepsReady(1, At(phase, territory), 10 + after));
    }
}
