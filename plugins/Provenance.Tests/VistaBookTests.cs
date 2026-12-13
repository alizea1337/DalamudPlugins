using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Modules.Sightseeing.Logic;
using Xunit;

namespace Provenance.Tests;

public class VistaBookTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static Vista Spot(uint id, int number = 1, bool needsFirst = false) => new(
        id, number, "A Realm Reborn", "Barracuda Piers", "Limsa Lominsa", 128, 27, new Vector3(1, 2, 3),
        65698, "A Sight to Behold", needsFirst, "/lookout", 0, 0, new VistaWindow(0xffffff, []), "", 0,
        VistaVolume.FromLevel(new Vector3(1, 2, 3), 0));

    [Theory]
    [InlineData(true, false, false, false, VistaState.Recorded)]
    [InlineData(false, false, false, false, VistaState.NeedsQuest)]
    [InlineData(false, true, false, true, VistaState.NeedsFirst)]
    [InlineData(false, true, true, false, VistaState.NoRoute)]
    [InlineData(false, true, true, true, VistaState.Ready)]
    public void ChecksTheLogAndTravelBeforeOfferingTheTrip(bool recorded, bool quest, bool first, bool route, VistaState state)
    {
        var entry = VistaEntry.Check(Spot(21, 21, true), recorded, quest, first, route, [], Now);
        Assert.Equal(state, entry.State);
        Assert.Equal(state == VistaState.Ready, entry.ReadyNow);
        Assert.Equal(state == VistaState.Ready, entry.CanTravel(Now, 0));
    }

    [Fact]
    public void MissingLevelsNeverRenumberLaterVistasOrRestartTheSecondDawntrailPhase()
    {
        var first = new Dictionary<uint, uint> { [5] = 2162983 };
        Assert.Equal(21, Vista.NumberInExpansion(2162708, 0, first));
        Assert.Equal(2, Vista.NumberInExpansion(2162769, 1, first));
        Assert.Equal(29, Vista.NumberInExpansion(2163011, 5, first));
        Assert.Null(Vista.NumberInExpansion(2163011, 6, first));
        Assert.Null(Vista.NumberInExpansion(2162982, 5, first));
    }

    [Fact]
    public void FirstTwentyAndLaterExpansionsDoNotNeedTheFirstSet()
    {
        var entry = VistaEntry.Check(Spot(1), false, true, false, true, [], Now);
        Assert.Equal(VistaState.Ready, entry.State);
    }

    [Fact]
    public void FutureOrUnknownWindowsAreNeverReady()
    {
        var spot = Spot(1) with { Window = VistaWindow.FromSheet(800, 1159, 7, 0, [])! };
        var future = VistaEntry.Check(spot, false, true, true, true, [(7, 100)], Now);
        Assert.Equal(VistaState.Later, future.State);
        Assert.Equal(Now.AddSeconds(1400), future.Next);
        Assert.False(future.ReadyNow);
        Assert.False(future.CanTravel(Now, 0));
        var unknown = VistaEntry.Check(spot, false, true, true, true, [], Now);
        Assert.Equal(VistaState.NoForecast, unknown.State);
        Assert.False(unknown.ReadyNow);
        Assert.False(unknown.CanTravel(Now, 0));
    }

    [Fact]
    public void CanLeaveEarlyWithinTheTripLimitWithoutChangingTheReadyNowFilter()
    {
        var later = new VistaEntry(Spot(1), VistaState.Later, Now.AddMinutes(10));
        Assert.True(later.CanTravel(Now, 0));
        Assert.False(later.CanTravel(Now, 5));
        Assert.True(later.CanTravel(Now.AddMinutes(5), 5));
        Assert.False(later.CanTravel(Now.AddSeconds(-1), 15));
        Assert.False((later with { State = VistaState.NeedsQuest }).CanTravel(Now, 0));
        Assert.False((later with { State = VistaState.NoRoute }).CanTravel(Now, 0));
        Assert.Empty(VistaEntry.Find([later], VistaFilter.Ready, ""));
    }

    [Fact]
    public void SearchIncludesExpansionLocalNumberLocationAndCompletionFilter()
    {
        var first = new VistaEntry(Spot(1), VistaState.Recorded, null);
        var other = new VistaEntry(Spot(81) with { Expansion = "Heavensward" }, VistaState.Ready, Now);
        var later = new VistaEntry(Spot(2, 2), VistaState.Later, Now.AddMinutes(2));
        IReadOnlyList<VistaEntry> all = [first, other, later];
        Assert.Equal([other], VistaEntry.Find(all, VistaFilter.Ready, "limsa"));
        Assert.Equal([first], VistaEntry.Find(all, VistaFilter.Recorded, "001"));
        Assert.Equal([other], VistaEntry.Find(all, VistaFilter.Missing, "Heavensward"));
        Assert.Equal([later], VistaEntry.Find(all, VistaFilter.Missing, "002"));
        Assert.Equal([other, later], VistaEntry.Find(all, VistaFilter.Missing, " piers "));
    }
}
