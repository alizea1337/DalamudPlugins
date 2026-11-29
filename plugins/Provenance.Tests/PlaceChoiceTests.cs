using System;
using System.Collections.Generic;
using Provenance.Core.Logic.SavedPlaces;
using Xunit;

namespace Provenance.Tests;

public class PlaceChoiceTests
{
    private static PlaceOption Option(int id, double seconds, bool here = false) => new(id, seconds, here);

    [Fact]
    public void APlaceInThisZoneComesFirstEvenWhenAnotherZonesIsQuicker()
    {
        var options = new List<PlaceOption> { Option(1, 20), Option(2, 90, here: true) };
        Assert.Equal(2, PlaceChoice.Pick(options, new Random(1)));
    }

    [Fact]
    public void PlacesAboutAsNearAreTakenInTurnByChanceAndAFartherOneNever()
    {
        // 110 s is within a fifth of 100 s; 125 s is not.
        var options = new List<PlaceOption> { Option(1, 100), Option(2, 110), Option(3, 125) };
        var picked = new HashSet<int>();
        for (var seed = 0; seed < 200; seed++) picked.Add(PlaceChoice.Pick(options, new Random(seed))!.Value);
        Assert.Equal(new HashSet<int> { 1, 2 }, picked);
    }

    [Fact]
    public void ThePlacePickedBeforeStaysWhileItsStillAboutAsNear()
    {
        var options = new List<PlaceOption> { Option(1, 100), Option(2, 110), Option(3, 300) };
        for (var seed = 0; seed < 50; seed++) Assert.Equal(2, PlaceChoice.Pick(options, new Random(seed), keep: 2));
        // No longer about as near (or gone): picked afresh.
        for (var seed = 0; seed < 50; seed++) Assert.NotEqual(3, PlaceChoice.Pick(options, new Random(seed), keep: 3));
    }

    [Fact]
    public void ACraftingPlaceInThisZoneIsWhereTheRunCrafts()
    {
        var options = new List<PlaceOption> { Option(1, 30), Option(2, 60, here: true) };
        var d = PlaceChoice.ForCrafting(options, NoPlaceRule.CraftWhereSafe, cosmic: false, safeHere: false, aetheryteInZone: true, new Random(1));
        Assert.Equal(new CraftDecision(CraftAt.Place, 2), d);
    }

    [Theory]
    // No place in this zone, the default rule: right here when it's safe, else at the zone's aetheryte.
    [InlineData(true, true, CraftAt.Here)]
    [InlineData(false, true, CraftAt.Aetheryte)]
    // Out in the field with no aetheryte to go to: here is all there is.
    [InlineData(false, false, CraftAt.Here)]
    public void WithoutAPlaceInThisZoneTheRunCraftsWhereItsSafe(bool safeHere, bool aetheryte, CraftAt at)
    {
        var elsewhere = new List<PlaceOption> { Option(1, 40) };
        var d = PlaceChoice.ForCrafting(elsewhere, NoPlaceRule.CraftWhereSafe, cosmic: false, safeHere, aetheryte, new Random(1));
        Assert.Equal(new CraftDecision(at), d);
    }

    [Fact]
    public void TravellingToAnotherZoneTakesTheNearestPlaceThere()
    {
        var elsewhere = new List<PlaceOption> { Option(1, 200), Option(2, 50) };
        var d = PlaceChoice.ForCrafting(elsewhere, NoPlaceRule.TravelToNearest, cosmic: false, safeHere: true, aetheryteInZone: true, new Random(1));
        Assert.Equal(new CraftDecision(CraftAt.Place, 2), d);
    }

    [Fact]
    public void TravellingWithNoPlaceAnywhereFallsBackToWhereItsSafe()
    {
        var d = PlaceChoice.ForCrafting(new List<PlaceOption>(), NoPlaceRule.TravelToNearest, cosmic: false, safeHere: false, aetheryteInZone: true, new Random(1));
        Assert.Equal(new CraftDecision(CraftAt.Aetheryte), d);
    }

    [Fact]
    public void CosmicExplorationNeverLeavesThePlanetToCraft()
    {
        var elsewhere = new List<PlaceOption> { Option(1, 50) };
        var d = PlaceChoice.ForCrafting(elsewhere, NoPlaceRule.TravelToNearest, cosmic: true, safeHere: true, aetheryteInZone: false, new Random(1));
        Assert.Equal(new CraftDecision(CraftAt.Here), d);
        var onPlanet = new List<PlaceOption> { Option(1, 50), Option(2, 80, here: true) };
        Assert.Equal(new CraftDecision(CraftAt.Place, 2),
            PlaceChoice.ForCrafting(onPlanet, NoPlaceRule.TravelToNearest, cosmic: true, safeHere: true, aetheryteInZone: false, new Random(1)));
    }

    [Theory]
    [InlineData(100, 120, true)]
    [InlineData(100, 121, false)]
    // Short trips: up to 15 s more still counts as about as near.
    [InlineData(30, 45, true)]
    [InlineData(30, 46, false)]
    [InlineData(0, 15, true)]
    public void AboutAsNearIsAFifthMoreOrFifteenSecondsWhicheverIsMore(double nearest, double other, bool close)
        => Assert.Equal(close, PlaceChoice.AboutAsNear(nearest, other));
}

public class TripTimeTests
{
    [Fact]
    public void BeingThereTakesNoTime() => Assert.Equal(0, TripTime.Seconds(new Trip()));

    [Fact]
    public void AWalkGoesBySpeedAndEachLoadingScreenAddsItsWait()
    {
        // About 8 yalms a second on the way; a teleport about 14 s; a door or an innkeeper about 12 s; the aethernet about 30 s.
        Assert.Equal(10, TripTime.Seconds(new Trip(WalkYalms: 80)), 1);
        Assert.Equal(19, TripTime.Seconds(new Trip(Teleport: true, WalkYalms: 40)), 1);
        Assert.Equal(14 + 30 + 12 + 5, TripTime.Seconds(new Trip(Teleport: true, Aethernet: true, Doors: 1, WalkYalms: 40)), 1);
    }

    [Fact]
    public void AShortWalkInTheZoneBeatsATeleportToAnotherZone()
        => Assert.True(TripTime.Seconds(new Trip(WalkYalms: 100)) < TripTime.Seconds(new Trip(Teleport: true, WalkYalms: 10)));
}

public class PlaceListTests
{
    [Fact]
    public void EachPlaceGetsItsOwnIdAndTwoSpotsStayTwo()
    {
        var list = new List<SavedPlace>();
        var a = PlaceList.Add(list, new SavedPlace { Kind = PlaceKind.Spot, Territory = 129, HasPoint = true, Name = "Bench" });
        var b = PlaceList.Add(list, new SavedPlace { Kind = PlaceKind.Spot, Territory = 129, HasPoint = true, Name = "Bench" });
        Assert.Equal(2, list.Count);
        Assert.NotEqual(a.Id, b.Id);
    }

    [Fact]
    public void TheSameHouseOrInnAddedAgainOnlyGainsItsTicks()
    {
        // The crafting spot saved inside the house, then the same house picked to go to after a run.
        var list = new List<SavedPlace>();
        var spot = PlaceList.Add(list, new SavedPlace { Kind = PlaceKind.House, Aetheryte = 59, SubIndex = 1, HasPoint = true, CraftHere = true });
        var again = PlaceList.Add(list, new SavedPlace { Kind = PlaceKind.House, Aetheryte = 59, SubIndex = 1, AfterRun = true });
        Assert.Same(spot, again);
        Assert.Single(list);
        Assert.True(spot.CraftHere && spot.AfterRun);

        // Another of your estates is another place; so is an inn room once per innkeeper.
        PlaceList.Add(list, new SavedPlace { Kind = PlaceKind.Apartment, Aetheryte = 59, SubIndex = 2 });
        PlaceList.Add(list, new SavedPlace { Kind = PlaceKind.InnRoom, InnNpc = 1000974 });
        PlaceList.Add(list, new SavedPlace { Kind = PlaceKind.InnRoom, InnNpc = 1000974, AfterRun = true });
        Assert.Equal(3, list.Count);
    }
}
