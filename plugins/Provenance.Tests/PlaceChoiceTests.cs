using System;
using System.Collections.Generic;
using Provenance.Core.Logic.SavedPlaces;
using Xunit;

namespace Provenance.Tests;

public class PlaceChoiceTests
{
    private static PlaceOption Option(int id, double seconds, bool here = false) => new(id, seconds, here);

    [Fact]
    public void RandomCraftingCanPickADistantPlaceAndKeepsItForTheOrder()
    {
        PlaceOption[] options = [Option(1, 5, true), Option(2, 600, true), Option(3, 5)];
        var picks = new HashSet<int?>();
        for (int seed = 0; seed < 32; seed++)
        {
            var first = PlaceChoice.ForCrafting(options, NoPlaceRule.CraftWhereSafe, false, true, true, new Random(seed), randomise: true);
            picks.Add(first.Place);
            Assert.Equal(first, PlaceChoice.ForCrafting(options, NoPlaceRule.CraftWhereSafe, false, true, true, new Random(seed + 1), keep: first.Place, randomise: true));
        }
        Assert.Equal(new HashSet<int?> { 1, 2 }, picks);
    }

    [Fact]
    public void RandomCraftingHonoursTravelAndReplacesAnIneligiblePlace()
    {
        PlaceOption[] remote = [Option(1, 10), Option(2, 900)];
        var picks = new HashSet<int?>();
        for (int seed = 0; seed < 32; seed++)
            picks.Add(PlaceChoice.ForCrafting(remote, NoPlaceRule.TravelToNearest, false, true, true, new Random(seed), randomise: true).Place);
        Assert.Equal(new HashSet<int?> { 1, 2 }, picks);
        Assert.Equal(new CraftDecision(CraftAt.Aetheryte), PlaceChoice.ForCrafting(remote, NoPlaceRule.CraftWhereSafe, false, false, true, new Random(1), keep: 2, randomise: true));
        Assert.Equal(new CraftDecision(CraftAt.Here), PlaceChoice.ForCrafting(remote, NoPlaceRule.TravelToNearest, true, true, true, new Random(1), keep: 2, randomise: true));
        Assert.Equal(new CraftDecision(CraftAt.Place, 1), PlaceChoice.ForCrafting([remote[0]], NoPlaceRule.TravelToNearest, false, true, true, new Random(1), keep: 2, randomise: true));
    }

    [Fact]
    public void RandomCraftingKeepsTheChosenPlaceOnlyWhileTheTravelSettingAllowsIt()
    {
        PlaceOption[] options = [Option(1, 5), Option(2, 600, true)];
        Assert.Equal(2, PlaceChoice.ForCrafting(options, NoPlaceRule.TravelToNearest, false, true, true,
            new Random(1), keep: 1, randomise: true).Place);
    }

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

    [Theory]
    [InlineData(false, "the nearest one")]
    [InlineData(true, "one at random")]
    public void The_run_step_only_offers_a_place_in_this_zone_under_the_safe_rule(bool randomise, string choice)
    {
        var decision = PlaceChoice.ForCrafting([Option(1, 40)], NoPlaceRule.CraftWhereSafe, false, false, true, new Random(1), randomise: randomise);
        Assert.Equal(CraftAt.Aetheryte, decision.At);
        Assert.Equal($"If this zone has a reachable crafting place, the run picks {choice}.",
            PlaceChoice.OrderCraftRule(NoPlaceRule.CraftWhereSafe, randomise));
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

    [Fact]
    public void TicksSwitchInByIdAndOtherPlacesAreUnticked()
    {
        // One character's "Craft here" ticks, by id, switched into the shared list at their login.
        var list = new List<SavedPlace>();
        var inn = PlaceList.Add(list, new SavedPlace { Kind = PlaceKind.InnRoom, InnNpc = 1000974, CraftHere = true });
        var house = PlaceList.Add(list, new SavedPlace { Kind = PlaceKind.House, Aetheryte = 59, SubIndex = 1 });

        PlaceList.Tick(list, new HashSet<int> { house.Id, 99 }, (p, on) => p.CraftHere = on);

        Assert.False(inn.CraftHere);
        Assert.True(house.CraftHere);
        Assert.Equal([house.Id], PlaceList.Ticked(list, p => p.CraftHere));
    }
}

public class PlaceRulesTests
{
    [Fact]
    public void AnEstateIsTheSameOnlyWhenItsDistrictWardAndPlotMatchToo()
    {
        var house = new SavedPlace { Kind = PlaceKind.House, Aetheryte = 59, SubIndex = 1, District = 339, Ward = 4, Plot = 11 };
        Assert.True(house.IsEstate(59, 1, 339, 4, 11));
        // Another character's estate, or the free company moved: same teleport slot, somewhere else.
        Assert.False(house.IsEstate(59, 1, 339, 4, 12));
        Assert.False(house.IsEstate(59, 1, 340, 4, 11));
        Assert.False(house.IsEstate(59, 1, 339, 5, 11));
        Assert.False(house.IsEstate(59, 2, 339, 4, 11));
        // An apartment has no plot.
        var flat = new SavedPlace { Kind = PlaceKind.Apartment, Aetheryte = 60, SubIndex = 0, District = 339, Ward = 4 };
        Assert.True(flat.IsEstate(60, 0, 339, 4, null));
    }

    [Theory]
    // Cities, inn rooms, housing districts, house and apartment insides, Cosmic planets.
    [InlineData(0u, true)]
    [InlineData(2u, true)]
    [InlineData(13u, true)]
    [InlineData(14u, true)]
    [InlineData(60u, true)]
    // The field, and everything else (the Diadem 47, Eureka and Bozja, duties) is not safe.
    [InlineData(1u, false)]
    [InlineData(47u, false)]
    [InlineData(41u, false)]
    [InlineData(3u, false)]
    public void SafeToCraftIsAShortListOfZoneKinds(uint use, bool safe) => Assert.Equal(safe, SafeZones.IsSafe(use));

    [Fact]
    public void TheInnRoomEntryIsTheFirstAnswerOfTheLongestAnswerList()
    {
        // The Roost's own texts: a short list for strangers, the full one once the room is open.
        var gridania = new (string, string)[]
        {
            ("TEXT_WARPINNGRIDANIA_Q1_000_1", "What would you like to do?"),
            ("TEXT_WARPINNGRIDANIA_A1_000_1", "Ask about the Roost."),
            ("TEXT_WARPINNGRIDANIA_A1_000_2", "Nothing."),
            ("TEXT_WARPINNGRIDANIA_ANTOINAUT_000_3", "For many years, visitors to our fair city have flocked to our establishment."),
            ("TEXT_WARPINNGRIDANIA_A2_000_1", "Retire to an inn room."),
            ("TEXT_WARPINNGRIDANIA_A2_000_2", "Ask about resting."),
            ("TEXT_WARPINNGRIDANIA_A2_000_5", "Nothing."),
        };
        Assert.Equal("Retire to an inn room.", InnTexts.RoomEntry(gridania));
        var sharlayan = new (string, string)[]
        {
            ("TEXT_WARPINNOLDSHARLAYAN_Q1_000_100", "What would you like to do?"),
            ("TEXT_WARPINNOLDSHARLAYAN_A1_000_101", "Retire to your room."),
            ("TEXT_WARPINNOLDSHARLAYAN_A1_000_102", "Ask about the andron."),
            ("TEXT_WARPINNOLDSHARLAYAN_A1_000_103", "Nothing."),
        };
        Assert.Equal("Retire to your room.", InnTexts.RoomEntry(sharlayan));
        Assert.Null(InnTexts.RoomEntry(new (string, string)[] { ("TEXT_X_Q1_000_1", "What would you like to do?") }));
    }
}
