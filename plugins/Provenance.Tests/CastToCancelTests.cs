using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>A teleport the game took just before its trip was stopped: its cast comes up a moment later and is cancelled then, once.</summary>
public class CastToCancelTests
{
    private static readonly DateTime T0 = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void ACastThatComesUpAfterTheStopIsCancelledOnce()
    {
        var cast = new CastToCancel();
        cast.Asked();
        Assert.False(cast.Tick(At(0), casting: false, loading: false));
        cast.Stop(At(0.1));
        Assert.False(cast.Tick(At(0.2), casting: false, loading: false));
        Assert.True(cast.Tick(At(0.4), casting: true, loading: false));
        // The cancel takes a moment, and the player may cast again: neither is touched.
        Assert.False(cast.Tick(At(0.5), casting: true, loading: false));
        Assert.False(cast.Tick(At(1), casting: false, loading: false));
        Assert.False(cast.Tick(At(1.5), casting: true, loading: false));
    }

    [Fact]
    public void ACastTwoSecondsAfterTheStopIsThePlayersOwn()
    {
        var cast = new CastToCancel();
        cast.Asked();
        cast.Stop(At(0));
        Assert.False(cast.Tick(At(1.9), casting: false, loading: false));
        Assert.False(cast.Tick(At(2.1), casting: true, loading: false));
    }

    [Fact]
    public void WithoutATeleportStillToBeCastTheStopCancelsNothingLater()
    {
        // No teleport was asked for (a walk was stopped).
        var cast = new CastToCancel();
        cast.Stop(At(0));
        Assert.False(cast.Tick(At(0.2), casting: true, loading: false));
        // The trip's cast had already come up, and was broken off by moving, when the trip was stopped.
        cast.Asked();
        Assert.False(cast.Tick(At(10), casting: true, loading: false));
        Assert.False(cast.Tick(At(11), casting: false, loading: false));
        cast.Stop(At(11.5));
        Assert.False(cast.Tick(At(12), casting: true, loading: false));
    }

    [Fact]
    public void ANewTeleportOrALoadingScreenTakesTheStopBack()
    {
        // Another trip starts at once: its teleport is wanted.
        var cast = new CastToCancel();
        cast.Asked();
        cast.Stop(At(0));
        cast.Asked();
        Assert.False(cast.Tick(At(0.3), casting: true, loading: false));
        // Past the cast nothing undoes a teleport; what is cast on the other side is the player's.
        cast.Asked();
        cast.Stop(At(10));
        Assert.False(cast.Tick(At(10.5), casting: false, loading: true));
        Assert.False(cast.Tick(At(11), casting: true, loading: false));
    }
}
