using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>/prov flag: where the flag lies and what is under way decide what it does, and floors over each other at the flag are said.</summary>
public class FlagTripTests
{
    private const uint Here = 134, Elsewhere = 137;

    private static FlagStep Decide(uint? flag, bool ward = false, bool closed = false, bool working = false, bool paused = false)
        => FlagTrip.Decide(Here, flag, ward, closed, working, paused);

    [Fact]
    public void AFlagInTheZoneIsWalkedToAndOneElsewhereIsTravelledTo()
    {
        Assert.Equal(FlagStep.Walk, Decide(Here));
        Assert.Equal(FlagStep.Travel, Decide(Elsewhere));
        Assert.Equal(FlagStep.NoFlag, Decide(null));
    }

    [Fact]
    public void AWardAndAPlaceNoTripLeadsToAreRefused()
    {
        Assert.Equal(FlagStep.Ward, Decide(Elsewhere, ward: true));
        Assert.Equal(FlagStep.Closed, Decide(Elsewhere, closed: true));
        // Standing in it, the flag is walked to as ever.
        Assert.Equal(FlagStep.Walk, Decide(Here, ward: true));
        Assert.Equal(FlagStep.Walk, Decide(Here, closed: true));
    }

    [Fact]
    public void AWorkingRunRefusesEveryFlagAndAPausedOneOnlyTheTripOutOfTheZone()
    {
        Assert.Equal(FlagStep.Working, Decide(Here, working: true));
        Assert.Equal(FlagStep.Working, Decide(Elsewhere, working: true));
        Assert.Equal(FlagStep.Working, Decide(null, working: true));
        Assert.Equal(FlagStep.Walk, Decide(Here, paused: true));
        Assert.Equal(FlagStep.Paused, Decide(Elsewhere, paused: true));
    }

    /// <summary>The ground near a height, as the map answers it: the nearest floor within the reach asked for.</summary>
    private static Func<float, float, float?> Map(params float[] floors)
        => (y, within) => floors.Where(f => MathF.Abs(f - y) <= within).OrderBy(f => MathF.Abs(f - y)).Select(f => (float?)f).FirstOrDefault();

    [Fact]
    public void EveryFloorOverTheSpotIsFoundOnceAndTheStepsOfOneFloorCountAsOne()
    {
        Assert.Equal([12f], FlagFloors.At(Map(12), 0));
        Assert.Equal([-40f, 3f, 21.5f], FlagFloors.At(Map(-40, 3, 21.5f), 10));
        Assert.Single(FlagFloors.At(Map(3, 4.5f), 0));
        Assert.Empty(FlagFloors.At(Map(), 0));
    }

    [Fact]
    public void TheNearestOtherFloorIsMeasuredFromWhereTheCharacterStands()
    {
        Assert.Equal(18.5f, FlagFloors.Other([-40f, 3f, 21.5f], 3));
        Assert.Equal(-43f, FlagFloors.Other([-40f, 3f], 3.4f)!.Value, 0.5f);
        Assert.Null(FlagFloors.Other([3f], 3));
        // Not on any of the floors found: nothing is said.
        Assert.Null(FlagFloors.Other(new List<float>(), 3));
    }
}
