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
        65698, "A Sight to Behold", needsFirst, "/lookout", 0, 0, new VistaWindow(0xffffff, []), "");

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
        Assert.Equal(state == VistaState.Ready, entry.CanGo);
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
        Assert.False(future.CanGo);
        var unknown = VistaEntry.Check(spot, false, true, true, true, [], Now);
        Assert.Equal(VistaState.NoForecast, unknown.State);
        Assert.False(unknown.CanGo);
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
