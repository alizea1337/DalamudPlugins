using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The speed in a zone not ridden in yet, estimated from what the game shows without a session (<see cref="SpeedEstimate"/>): the zone's
/// speed steps (its quest or unlock link, then its riding map: <see cref="RideSteps"/>) and the speeds this character has in other zones
/// with the same steps unlocked. A measured zone keeps its measured speed; with nothing readable the assumed 12 and 20 stand.
/// </summary>
public class NavSpeedEstimateTests
{
    private const ulong Me = 77;

    [Fact]
    public void AZonesStepsAreItsQuestAndItsRidingMapEachOnce()
    {
        // Middle La Noscea: its story quest, then its riding map's unlock link.
        Assert.Equal(new uint[] { 66260, 353 }, RideSteps.Links(66260, 353));
        // Lakeland: one step, the riding map (the speed sheet names the same unlock link).
        Assert.Equal(new uint[] { 407 }, RideSteps.Links(407, 407));
        // A housing district: the quest only; a zone with no speed row and no map: none.
        Assert.Equal(new uint[] { 70058 }, RideSteps.Links(70058, 0));
        Assert.Empty(RideSteps.Links(0, 0));
    }

    [Fact]
    public void ARidingMapIsTheUnlockItemThatSaysMountSpeedHasIncreased()
    {
        Assert.True(RideSteps.IsRidingMap(RideSteps.UnlockAction, 1306));
        Assert.True(RideSteps.IsRidingMap(RideSteps.UnlockAction, 1307));
        // An emote book (the same item action, another message) and another action with the message's number: not riding maps.
        Assert.False(RideSteps.IsRidingMap(RideSteps.UnlockAction, 5211));
        Assert.False(RideSteps.IsRidingMap(853, 1306));
    }

    [Fact]
    public void TheStepsUnlockedSayNonePartlyOrAll()
    {
        var done = new HashSet<uint> { 66260 };
        Assert.Equal(RideUnlock.Partly, RideSteps.State([66260, 353], done.Contains));
        Assert.Equal(RideUnlock.None, RideSteps.State([66261, 354], done.Contains));
        Assert.Equal(RideUnlock.All, RideSteps.State([66260], done.Contains));
        // No step known for the zone: nothing to say.
        Assert.Null(RideSteps.State([], done.Contains));
    }

    private static SpeedBook Book(params (uint Zone, float Ride, float? Fly)[] zones)
    {
        var book = new SpeedBook();
        foreach (var (zone, ride, fly) in zones)
        {
            // Two agreeing rides well off the assumed speed: a zone's first rides take their speed at once.
            for (var i = 0; i < 2; i++)
            {
                book.Add(Me, zone, SpeedKind.Ride, ride, 2);
                if (fly is { } f) book.Add(Me, zone, SpeedKind.Fly, f, 2);
            }
            Assert.Equal(ride, book.Measured(Me, zone).Ride);
        }
        return book;
    }

    [Fact]
    public void AZoneNeverRiddenInGetsTheSpeedOfZonesWithTheSameStepsUnlocked()
    {
        // Measured: zone 134 (all steps) at 13.5 and flying 23, zone 135 (the quest only) at 9.6, zone 137 (the quest only) at 10.
        var book = Book((134, 13.5f, 23f), (135, 9.6f, null), (137, 10f, null));
        var unlock = new Dictionary<uint, RideUnlock?> { [134] = RideUnlock.All, [135] = RideUnlock.Partly, [137] = RideUnlock.Partly, [140] = RideUnlock.Partly, [141] = RideUnlock.All };
        var times = SpeedEstimate.Times(book, TripTimeModel.Starting, Me, 140, z => unlock.GetValueOrDefault(z));
        Assert.Equal(9.8f, times.RideSpeed, 3);
        // Flying has no steps: the speed this character flies elsewhere.
        Assert.Equal(23f, times.FlySpeed, 3);
        Assert.Equal(13.5f, SpeedEstimate.Times(book, TripTimeModel.Starting, Me, 141, z => unlock.GetValueOrDefault(z)).RideSpeed, 3);
    }

    [Fact]
    public void AnotherZoneCountsOnlyWhenItsMeasuredSpeedFitsItsSteps()
    {
        // Zone 134 says every step yet was measured at 8.5 (a speed only fewer steps give: its steps were read wrongly, or a slow way
        // spoiled its rides); zone 135 says the quest only yet was measured at 13. Neither counts: the other zones of the same steps do.
        var book = Book((134, 8.5f, null), (138, 13.2f, null), (135, 13f, null), (137, 9.4f, null));
        var unlock = new Dictionary<uint, RideUnlock?> { [134] = RideUnlock.All, [138] = RideUnlock.All, [135] = RideUnlock.Partly, [137] = RideUnlock.Partly };
        Assert.Equal(13.2f, SpeedEstimate.Times(book, TripTimeModel.Starting, Me, 141, z => z == 141 ? RideUnlock.All : unlock.GetValueOrDefault(z)).RideSpeed, 3);
        Assert.Equal(9.4f, SpeedEstimate.Times(book, TripTimeModel.Starting, Me, 140, z => z == 140 ? RideUnlock.Partly : unlock.GetValueOrDefault(z)).RideSpeed, 3);
        // With only a misfit of the same steps measured: the steps' own speed.
        var misfit = Book((134, 8.5f, null));
        Assert.Equal(TripTimeModel.StartingRideSpeed, SpeedEstimate.Times(misfit, TripTimeModel.Starting, Me, 141, _ => RideUnlock.All).RideSpeed);
    }

    [Fact]
    public void WithNoZoneOfTheSameStepsTheStepsSpeedStands()
    {
        var book = Book((134, 13.5f, null));
        // Only the quest unlocked here, no such zone measured: the speed without the riding map (a starting value).
        var partly = SpeedEstimate.Times(book, TripTimeModel.Starting, Me, 140, z => z == 134 ? RideUnlock.All : RideUnlock.Partly);
        Assert.Equal(SpeedEstimate.WithoutRidingMap, partly.RideSpeed);
        Assert.Equal(TripTimeModel.StartingFlySpeed, partly.FlySpeed);
        // Every step unlocked and no such zone measured: the assumed speed.
        var all = SpeedEstimate.Times(new SpeedBook(), TripTimeModel.Starting, Me, 140, _ => RideUnlock.All);
        Assert.Equal(TripTimeModel.StartingRideSpeed, all.RideSpeed);
    }

    [Fact]
    public void AMeasuredZoneKeepsItsMeasuredSpeed()
    {
        var book = Book((134, 13.5f, 23f), (140, 10.8f, 17f));
        var times = SpeedEstimate.Times(book, TripTimeModel.Starting, Me, 140, z => z == 134 ? RideUnlock.All : RideUnlock.Partly);
        Assert.Equal(10.8f, times.RideSpeed, 3);
        Assert.Equal(17f, times.FlySpeed, 3);
    }

    [Fact]
    public void NothingReadableFallsBackToTheAssumedSpeedsWithoutAnError()
    {
        var book = Book((134, 9.5f, 23f));
        // The zone's steps can't be read (no speed row, the sheets changed in a patch, logged out): nothing is guessed from other zones.
        var times = SpeedEstimate.Times(book, TripTimeModel.Starting, Me, 140, _ => null);
        Assert.Equal(TripTimeModel.StartingRideSpeed, times.RideSpeed);
        // Flying has no steps: still the speed this character flies elsewhere.
        Assert.Equal(23f, times.FlySpeed, 3);
        // No character (logged out): the assumed speeds.
        var nobody = SpeedEstimate.Times(book, TripTimeModel.Starting, 0, 140, _ => RideUnlock.Partly);
        Assert.Equal(TripTimeModel.StartingRideSpeed, nobody.RideSpeed);
        Assert.Equal(TripTimeModel.StartingFlySpeed, nobody.FlySpeed);
        // A reading that fails is the same as nothing readable.
        var failing = SpeedEstimate.Times(book, TripTimeModel.Starting, Me, 140, _ => throw new InvalidOperationException("sheet gone"));
        Assert.Equal(TripTimeModel.StartingRideSpeed, failing.RideSpeed);
    }
}
