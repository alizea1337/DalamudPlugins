using System.Numerics;
using Provenance.Core.Logic.SavedPlaces;
using Xunit;

namespace Provenance.Tests;

public class EstateApproachTests
{
    [Theory]
    [InlineData(PlaceKind.House, false, 85f, false)]
    [InlineData(PlaceKind.House, false, 8f, true)]
    [InlineData(PlaceKind.House, false, 45f, true)]
    [InlineData(PlaceKind.House, false, 61f, false)]
    [InlineData(PlaceKind.House, true, 48f, true)]
    [InlineData(PlaceKind.House, true, 85f, false)]
    [InlineData(PlaceKind.Apartment, false, 8f, false)]
    [InlineData(PlaceKind.Apartment, true, 8f, true)]
    public void OnlyApproachAnEntranceFromTheSelectedEstate(PlaceKind kind, bool usedEstateTeleport, float distance, bool walk)
    {
        Assert.Equal(walk, EstateApproach.CanWalkToDoor(kind, usedEstateTeleport, distance));
    }

    [Theory]
    [InlineData(true, 20f, WayIn.Door)]
    [InlineData(false, 20f, WayIn.PlotEntrance)]
    [InlineData(false, 60f, WayIn.PlotEntrance)]
    [InlineData(false, 61f, WayIn.Teleport)]
    [InlineData(false, null, WayIn.Teleport)]
    public void ARunStartingBesideTheHouseWalksThereInsteadOfTeleporting(bool doorInReach, float? toPlotEntrance, object way)
    {
        Assert.Equal((WayIn)way, EstateApproach.Next(doorInReach, toPlotEntrance, usedEstateTeleport: false, walkFailed: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWalkThatFailedIsNotTriedAgainBeforeTheTeleport(bool doorInReach)
    {
        Assert.Equal(WayIn.Teleport, EstateApproach.Next(doorInReach, 20f, usedEstateTeleport: false, walkFailed: true));
    }

    [Theory]
    [InlineData(false, true, false, false, true)]
    [InlineData(true, true, false, false, false)]
    [InlineData(false, false, false, false, false)]
    [InlineData(false, true, true, false, false)]
    [InlineData(false, true, false, true, false)]
    public void OnlyAWalkThatFoundNoWayFallsBackToTheTeleport(bool usedEstateTeleport, bool inWard, bool stoppedByPlayer, bool steeredByOther, bool teleport)
    {
        Assert.Equal(teleport, EstateApproach.TeleportAfterWalk(usedEstateTeleport, inWard, stoppedByPlayer, steeredByOther));
    }

    [Theory]
    [InlineData(true, true, WayIn.Door)]
    [InlineData(true, false, WayIn.Door)]
    [InlineData(false, true, WayIn.WaitForDoor)]
    [InlineData(false, false, WayIn.WaitForDoor)]
    public void AfterTheEstateTeleportTheTripNeverTeleportsAgain(bool doorInReach, bool walkFailed, object way)
    {
        Assert.Equal((WayIn)way, EstateApproach.Next(doorInReach, 20f, usedEstateTeleport: true, walkFailed));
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
