using System;
using Provenance.Modules.Deliveries.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class DeliveryRunStartTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 7, 0, 0, DateTimeKind.Utc);
    private static readonly DeliveryRunStart Start = new(Character: 123, Week: 40, At: Now);

    private static DeliveryRunEnd Ends(bool loggedIn = true, ulong character = 123, long week = 40, double minutes = 10, int limit = 0, bool busy = false)
        => Start.Ends(loggedIn, character, week, Now.AddMinutes(minutes), limit, busy);

    [Fact]
    public void TheSameCharacterInTheSameWeekGoesOn()
    {
        Assert.Equal(DeliveryRunEnd.None, Ends());
        // The character's id can't be read for a moment (a loading screen): that is no change.
        Assert.Equal(DeliveryRunEnd.None, Ends(character: 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALogoutOrAnotherCharacterEndsTheRunAtOnce(bool busy)
    {
        Assert.Equal(DeliveryRunEnd.LoggedOut, Ends(loggedIn: false, busy: busy));
        Assert.Equal(DeliveryRunEnd.Character, Ends(character: 124, busy: busy));
    }

    [Fact]
    public void TheWeeklyResetWaitsForTheNodeOrHandInUnderWay()
    {
        Assert.Equal(DeliveryRunEnd.None, Ends(week: 41, busy: true));
        Assert.Equal(DeliveryRunEnd.Week, Ends(week: 41));
    }

    [Fact]
    public void TheTimeLimitWaitsForTheNodeOrHandInUnderWay()
    {
        Assert.Equal(DeliveryRunEnd.None, Ends(minutes: 59, limit: 60));
        Assert.Equal(DeliveryRunEnd.None, Ends(minutes: 61, limit: 60, busy: true));
        Assert.Equal(DeliveryRunEnd.TimeLimit, Ends(minutes: 60, limit: 60));
    }

    [Fact]
    public void WithoutATimeLimitTheRunTakesAsLongAsItNeeds()
        => Assert.Equal(DeliveryRunEnd.None, Ends(minutes: 1000, limit: 0));
}
