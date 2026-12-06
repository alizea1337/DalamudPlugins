using Provenance.Core.Logic.SavedPlaces;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Inside a house, an apartment or an inn room, the whole room is safe to craft in: the saved point is where the run likes to
/// stand, not a condition for crafting there (0.35.3 report: inside the crafting house, the walk to the saved spot failed and the
/// house was left out for the session).
/// </summary>
public class SavedPlaceInsideTests
{
    [Theory]
    [InlineData(PlaceKind.House, true)]
    [InlineData(PlaceKind.Apartment, true)]
    [InlineData(PlaceKind.InnRoom, true)]
    // A spot out in the world (or out in a housing ward): only the spot itself is known to be safe.
    [InlineData(PlaceKind.Spot, false)]
    public void BeingInsideIsEnoughForAHouseAnApartmentOrAnInnRoom(PlaceKind kind, bool enough)
        => Assert.Equal(enough, new SavedPlace { Kind = kind, HasPoint = true, Radius = 3 }.InsideIsEnough);

    [Fact]
    public void ASpotSavedOutInAHousingWardNeedsItsSpot()
        => Assert.False(new SavedPlace { Kind = PlaceKind.Spot, Aetheryte = 97, HasPoint = true }.InsideIsEnough);
}
