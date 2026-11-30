using System;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class StellarReleaseTests
{
    [Fact]
    public void WhenTheMissionChangesOnlyTheOriginalPlayersGearCanBePutAway()
    {
        var old = new StellarSession(36, 1319, 800, 18);
        var next = old with { Mission = 900 };
        var now = DateTime.UnixEpoch;
        var gear = new FishingGearOwnership();
        gear.Issued(FishingGear.Rod, now);
        gear.Observe(now, true, false, false);
        Assert.False(old.Active(next));
        Assert.False(old.Expired(next));
        Assert.True(old.Expired(next with { Mission = 0 }));
        Assert.False(old.Expired(next with { Mission = 0, Job = 17 }));
        Assert.False(old.Expired(next with { Mission = 0, Character = 50 }));
        Assert.True(old.SamePlace(next with { Job = 17 }));
        Assert.Equal(FishingIds.Rest, old.StowRod(next, gear, false, RodPhase.LineOut));
        Assert.Equal(0u, old.StowRod(next, gear, false, RodPhase.Busy));
        Assert.Equal(FishingIds.Quit, old.StowRod(next with { Mission = 0 }, gear, false, RodPhase.Ready));
        Assert.Equal(0u, old.StowRod(next with { Job = 17 }, gear, false, RodPhase.Ready));
        Assert.False(old.SamePlace(next with { Character = 50 }));
        Assert.False(old.SamePlace(next with { Territory = 1237 }));
        Assert.False(default(StellarSession).SamePlace(default));
        Assert.Equal(0u, old.StowRod(next with { Character = 50 }, gear, false, RodPhase.Ready));
        Assert.Equal(0u, old.StowRod(next, gear, true, RodPhase.Ready));
        gear.ManualCast(now.AddSeconds(1));
        Assert.Equal(0u, old.StowRod(next, gear, false, RodPhase.LineOut));
    }
}
