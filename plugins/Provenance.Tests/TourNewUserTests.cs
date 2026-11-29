using Provenance.Core.Logic.Tour;
using Xunit;

namespace Provenance.Tests;

public class TourNewUserTests
{
    [Fact]
    public void NoSavedSettingsMeansANewUser()
        => Assert.True(NewUser.IsNew(hadFile: false, default));

    [Fact]
    public void ASavedFileWithNothingDoneInItIsStillANewUser()
        => Assert.True(NewUser.IsNew(hadFile: true, default));

    [Theory]
    [InlineData(nameof(UseSignals.CharacterChecked))]
    [InlineData(nameof(UseSignals.OrderUsed))]
    [InlineData(nameof(UseSignals.FavouritesSaved))]
    [InlineData(nameof(UseSignals.PlacesSaved))]
    [InlineData(nameof(UseSignals.LandingsSaved))]
    [InlineData(nameof(UseSignals.SomethingStarted))]
    [InlineData(nameof(UseSignals.RetainersSeen))]
    [InlineData(nameof(UseSignals.CosmicRecorded))]
    public void AnySignOfRealUseInASavedFileMeansAnExistingUser(string signal)
    {
        var s = signal switch
        {
            nameof(UseSignals.CharacterChecked) => new UseSignals { CharacterChecked = true },
            nameof(UseSignals.OrderUsed) => new UseSignals { OrderUsed = true },
            nameof(UseSignals.FavouritesSaved) => new UseSignals { FavouritesSaved = true },
            nameof(UseSignals.PlacesSaved) => new UseSignals { PlacesSaved = true },
            nameof(UseSignals.LandingsSaved) => new UseSignals { LandingsSaved = true },
            nameof(UseSignals.SomethingStarted) => new UseSignals { SomethingStarted = true },
            nameof(UseSignals.RetainersSeen) => new UseSignals { RetainersSeen = true },
            _ => new UseSignals { CosmicRecorded = true },
        };
        Assert.False(NewUser.IsNew(hadFile: true, s));
    }

    [Fact]
    public void ANewUserGetsTheTourAtTheWelcome()
    {
        var t = NewUser.StartingTour(hadFile: false, default);
        Assert.True(t.Showing);
        Assert.Equal(TourStep.Welcome, t.Step);
    }

    [Fact]
    public void AnExistingUserIsNotForcedThroughIt()
        => Assert.False(NewUser.StartingTour(hadFile: true, new UseSignals { OrderUsed = true }).Showing);

    [Fact]
    public void OnlyAFirstSettingsFileGetsTheNewSafetyDefaults()
    {
        Assert.True(NewUser.GetsSafetyDefaults(hadFile: false));
        // A file from before, even one with nothing done in it, keeps the safety settings it has.
        Assert.False(NewUser.GetsSafetyDefaults(hadFile: true));
    }
}
