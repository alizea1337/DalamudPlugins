using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>A talk the game refused from the mount: off the mount first and tried again on foot, before it counts as refused.</summary>
public class MountedRefusalTests
{
    private static readonly DateTime T0 = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void Refused_on_the_mount_it_gets_off_and_talks_again_once_the_dismount_has_settled()
    {
        var off = new MountedRefusal();
        Assert.Equal(AfterRefusal.GetOff, off.Next(At(0), refused: true, mounted: true, inFlight: false));
        Assert.Equal(AfterRefusal.Wait, off.Next(At(0.3), refused: true, mounted: true, inFlight: false));
        Assert.True(off.Settling(At(0.3)));
        // Off the mount: its refusal no longer holds, the click waits until the character stands.
        Assert.Equal(AfterRefusal.Talk, off.Next(At(0.9), refused: false, mounted: false, inFlight: false));
        Assert.True(off.Settling(At(0.9)));
        Assert.False(off.Settling(At(1.5)));
    }

    [Fact]
    public void A_dismount_that_does_not_happen_is_pressed_once_more_and_then_the_refusal_stands()
    {
        var off = new MountedRefusal();
        Assert.Equal(AfterRefusal.GetOff, off.Next(At(0), refused: true, mounted: true, inFlight: false));
        Assert.Equal(AfterRefusal.Wait, off.Next(At(1.4), refused: true, mounted: true, inFlight: false));
        Assert.Equal(AfterRefusal.GetOff, off.Next(At(1.5), refused: true, mounted: true, inFlight: false));
        Assert.Equal(AfterRefusal.Wait, off.Next(At(2.9), refused: true, mounted: true, inFlight: false));
        // For as long as the visit goes on looking.
        for (var t = 3; t <= 20; t++) Assert.Equal(AfterRefusal.Fail, off.Next(At(t), refused: true, mounted: true, inFlight: false));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Refused_on_foot_or_in_the_air_it_stands_at_once(bool mounted, bool inFlight)
    {
        var off = new MountedRefusal();
        Assert.Equal(AfterRefusal.Fail, off.Next(At(0), refused: true, mounted, inFlight));
        Assert.False(off.Settling(At(0)));
    }

    [Fact]
    public void Refused_again_on_foot_it_stands()
    {
        var off = new MountedRefusal();
        off.Next(At(0), refused: true, mounted: true, inFlight: false);
        Assert.Equal(AfterRefusal.Talk, off.Next(At(1), refused: false, mounted: false, inFlight: false));
        Assert.Equal(AfterRefusal.Fail, off.Next(At(4), refused: true, mounted: false, inFlight: false));
    }

    [Fact]
    public void A_visit_started_again_while_still_refused_on_the_mount_gets_its_own_dismount()
    {
        var off = new MountedRefusal();
        // The run was stopped here: nobody looks until the visit is started again.
        Assert.Equal(AfterRefusal.GetOff, off.Next(At(0), refused: true, mounted: true, inFlight: false));
        Assert.Equal(AfterRefusal.GetOff, off.Next(At(6), refused: true, mounted: true, inFlight: false));
        Assert.Equal(AfterRefusal.GetOff, off.Next(At(7.5), refused: true, mounted: true, inFlight: false));
        Assert.Equal(AfterRefusal.Fail, off.Next(At(9), refused: true, mounted: true, inFlight: false));
    }

    [Fact]
    public void The_next_visit_gets_its_own_dismount()
    {
        var off = new MountedRefusal();
        off.Next(At(0), refused: true, mounted: true, inFlight: false);
        Assert.Equal(AfterRefusal.Fail, off.Next(At(3), refused: true, mounted: true, inFlight: false));
        Assert.Equal(AfterRefusal.Talk, off.Next(At(60), refused: false, mounted: true, inFlight: false));
        Assert.Equal(AfterRefusal.GetOff, off.Next(At(65), refused: true, mounted: true, inFlight: false));
    }
}
