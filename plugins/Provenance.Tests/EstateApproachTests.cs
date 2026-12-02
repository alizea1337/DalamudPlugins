using System.Numerics;
using Provenance.Core.Logic.SavedPlaces;
using Xunit;

namespace Provenance.Tests;

public class EstateApproachTests
{
    [Theory]
    [InlineData(PlaceKind.House, false, 85f, false)]
    [InlineData(PlaceKind.House, false, 8f, true)]
    [InlineData(PlaceKind.House, true, 48f, true)]
    [InlineData(PlaceKind.House, true, 85f, false)]
    [InlineData(PlaceKind.Apartment, false, 8f, false)]
    [InlineData(PlaceKind.Apartment, true, 8f, true)]
    public void OnlyApproachAnEntranceFromTheSelectedEstate(PlaceKind kind, bool usedEstateTeleport, float distance, bool walk)
    {
        Assert.Equal(walk, EstateApproach.CanWalkToDoor(kind, usedEstateTeleport, distance));
    }

    [Fact]
    public void TheLoadedDoorMustBeAtTheEntranceOfTheSavedPlot()
    {
        var entrance = new Vector3(-625.63f, 52f, -563.5f);
        Assert.True(EstateApproach.IsPlotDoor([entrance], 0, entrance + new Vector3(1, 0, 0)));
        Assert.False(EstateApproach.IsPlotDoor([entrance], 0, entrance + new Vector3(22, 0, 0)));
        Assert.False(EstateApproach.IsPlotDoor([entrance], 0, entrance + new Vector3(0, 15, 0)));
        Assert.False(EstateApproach.IsPlotDoor([Vector3.Zero], 0, Vector3.One));
    }

    [Fact]
    public void StandingBesideTheConfirmedApartmentBuildingAvoidsAnotherTeleport()
    {
        Assert.True(EstateApproach.CanWalkToDoor(PlaceKind.Apartment, false, 12f, atApartmentBuilding: true));
    }

    [Fact]
    public void NearbyPlotsCannotClaimOneAnothersDoor()
    {
        var own = new Vector3(20, 6, 40);
        var next = own + new Vector3(12, 0, 0);
        Vector3[] entrances = [own, next, Vector3.Zero];
        Assert.False(EstateApproach.IsPlotDoor(entrances, 0, next - new Vector3(4, 0, 0)));
        Assert.False(EstateApproach.IsPlotDoor(entrances, 0, (own + next) / 2));
        Assert.True(EstateApproach.IsPlotDoor(entrances, 0, own + new Vector3(0, 9, 0)));
        Assert.False(EstateApproach.IsPlotDoor(entrances, 2, Vector3.One));
    }
}
