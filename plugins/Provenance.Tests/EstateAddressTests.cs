using System.Collections.Generic;
using Provenance.Core.Logic.SavedPlaces;
using Xunit;

namespace Provenance.Tests;

public class EstateAddressTests
{
    [Fact]
    public void TheTeleportPickerShowsThePersonalHousesActualWardAndPlot()
    {
        var house = new EstateAddress(641, 7, 29, 42);
        var entry = EstateAddress.ForTeleport(641, PlaceKind.House, 0, 0, house);

        Assert.Equal("Shirogane, ward 8, plot 30 (house)", entry?.Label("Shirogane", "house"));
    }

    [Theory]
    [InlineData(1, 1, 0, 0)]
    [InlineData(8, 30, 7, 29)]
    [InlineData(30, 60, 29, 59)]
    public void SharedTeleportsSupplyTheirOwnOneBasedAddress(int ward, int plot, int expectedWard, int expectedPlot)
    {
        Assert.Equal(new EstateAddress(641, expectedWard, expectedPlot, 42),
            EstateAddress.ForTeleport(641, PlaceKind.House, ward, plot, null, verifiedHomeWorld: 42));
    }

    [Fact]
    public void ASharedTeleportWithoutAPackedIdNeedsAVerifiedHomeWorld()
    {
        Assert.Null(EstateAddress.ForTeleport(641, PlaceKind.House, 6, 10, null));
    }

    [Fact]
    public void TheVerifiedHomeWorldOnlyFillsAWorldMissingFromTheTicket()
    {
        var house = new EstateAddress(641, 5, 9);
        Assert.Null(EstateAddress.ForTeleport(641, PlaceKind.House, 0, 0, house));
        Assert.Equal(house with { World = 42 },
            EstateAddress.ForTeleport(641, PlaceKind.House, 0, 0, house, verifiedHomeWorld: 42));
        Assert.Equal(house with { World = 43 },
            EstateAddress.ForTeleport(641, PlaceKind.House, 0, 0, house with { World = 43 }, verifiedHomeWorld: 42));
    }

    [Fact]
    public void MissingOrContradictoryDataCannotMakeAnApartmentIntoAHouse()
    {
        var flat = new EstateAddress(641, 0, null, 42, Room: 4, ApartmentDivision: 1);
        Assert.Null(EstateAddress.ForTeleport(641, PlaceKind.House, 0, 0, null));
        Assert.Null(EstateAddress.ForTeleport(641, PlaceKind.House, 0, 0, flat));
        Assert.Null(EstateAddress.ForTeleport(641, PlaceKind.Apartment, 2, 1, flat));
        Assert.Null(EstateAddress.ForTeleport(641, PlaceKind.Apartment, 0, 0, flat with { District = 339 }));
        Assert.Equal("Shirogane, ward 1 (apartment)",
            EstateAddress.ForTeleport(641, PlaceKind.Apartment, 0, 0, flat)?.Label("Shirogane", "apartment"));
    }

    [Theory]
    [InlineData(0, 0, 0, PlaceKind.House)]
    [InlineData(128, 0, 0, PlaceKind.Apartment)]
    [InlineData(1, 0, 0, null)]
    [InlineData(0, 1, 0, null)]
    [InlineData(128, 2, 15, PlaceKind.House)]
    public void ThePrivateTeleportSelectorDeterminesWhatTheGameWillVisit(byte subIndex, int ward, int plot, PlaceKind? kind)
    {
        Assert.Equal(kind, EstateAddress.PrivateTeleportKind(subIndex, ward, plot));
    }

    [Fact]
    public void ASharedAddressMustAgreeWithTheHousesPackedId()
    {
        var house = new EstateAddress(641, 0, 0, 42);
        Assert.Equal(house, EstateAddress.ForTeleport(641, PlaceKind.House, 1, 1, house));
        Assert.Null(EstateAddress.ForTeleport(641, PlaceKind.House, 1, 2, house));
        Assert.Null(EstateAddress.ForTeleport(641, PlaceKind.House, 0, 2, null));
    }

    [Fact]
    public void TheHouseTeleportMustStillLeadToTheSavedProperty()
    {
        var saved = new SavedPlace { Kind = PlaceKind.House, District = 641, Ward = 0, Plot = 0, Aetheryte = 97, World = 42 };
        var house = new EstateAddress(641, 0, 0, 42);
        Assert.True(saved.IsEstate(97, 0, house));
        Assert.False(saved.IsEstate(97, 0, house with { Plot = null, Room = 4, ApartmentDivision = 0 }));
        Assert.False(saved.IsEstate(97, 0, house with { World = 43 }));
        Assert.False(saved.IsEstate(97, 0, house with { Plot = 8 }));
        Assert.False(saved.IsEstate(97, 128, house));
    }

    [Fact]
    public void AnApartmentsRoomAndDivisionDistinguishItFromAnotherRoomInTheSameWard()
    {
        var saved = new SavedPlace { Kind = PlaceKind.Apartment, District = 641, Ward = 3, Room = 4, ApartmentDivision = 1,
            Aetheryte = 97, SubIndex = 128 };
        var room = new EstateAddress(641, 3, null, Room: 4, ApartmentDivision: 1);
        Assert.True(saved.IsEstate(97, 128, room));
        Assert.False(saved.IsEstate(97, 128, room with { Room = 2 }));
        Assert.False(saved.IsEstate(97, 128, room with { ApartmentDivision = 0 }));
        Assert.False(saved.IsEstate(97, 128, room with { Plot = 4 }));
        saved.ApartmentDivision = null; // Existing settings predate stored divisions.
        Assert.True(saved.IsEstate(97, 128, room));
    }

    [Fact]
    public void TheSamePlotAndSlotOnAnotherWorldKeepsItsOwnCraftingAndReturnSettings()
    {
        var homes = new List<SavedPlace>();
        var first = PlaceList.Add(homes, new SavedPlace
        {
            Kind = PlaceKind.House, District = 641, Ward = 0, Plot = 0, Aetheryte = 97, World = 42, CraftHere = true,
        });
        var second = PlaceList.Add(homes, new SavedPlace
        {
            Kind = PlaceKind.House, District = 641, Ward = 0, Plot = 0, Aetheryte = 97, World = 43, AfterRun = true,
        });

        Assert.NotEqual(first.Id, second.Id);
        Assert.False(first.AfterRun);
        Assert.False(second.CraftHere);
    }
}
