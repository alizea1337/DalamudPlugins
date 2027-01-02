using System;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public class AreaLoadTests
{
    [Fact]
    public void SameZoneTeleportIsRecognisedOnTheNextSafeWorkerTick()
    {
        var loads = new AreaLoads();
        var teleport = loads.Sequence;
        // The destination is already the current territory. Only a later loading screen confirms the hop.
        Assert.False(loads.FinishedSince(teleport));
        loads.Observe(true);  // Only the framework observer runs during the screen.
        Assert.False(loads.FinishedSince(teleport));
        loads.Observe(false);
        Assert.True(loads.FinishedSince(teleport));
    }

    [Fact]
    public void ANewDoorOrConnectingTripCannotUseAnEarlierLoad()
    {
        var loads = new AreaLoads();
        var firstLeg = loads.Sequence;
        loads.Observe(true);
        loads.Observe(false);
        var door = loads.Sequence;
        Assert.True(loads.FinishedSince(firstLeg));
        Assert.False(loads.FinishedSince(door));
        loads.Observe(false);
        Assert.False(loads.FinishedSince(door));
        loads.Observe(true);
        var firstLoadingFrame = loads.Sequence;
        loads.Observe(true);
        loads.Observe(false);
        Assert.True(loads.FinishedSince(door));
        Assert.False(loads.FinishedSince(firstLoadingFrame));
    }

    [Fact]
    public void TheQuestScriptSettlesAgainWhenGaZiWarpsWithinTheSameTerritory()
    {
        var area = new QuestAreaSettle();
        var loads = new AreaLoads();
        var now = DateTime.UtcNow;
        bool Ready(double seconds) => area.Ready((180, loads.Sequence), loads.Loading, now.AddSeconds(seconds));
        Assert.False(Ready(0));
        Assert.True(Ready(2));
        // The quest readers skip the screen, but the framework observes both edges.
        loads.Observe(true);
        loads.Observe(false);
        Assert.False(Ready(12));
        Assert.False(Ready(13.9));
        Assert.True(Ready(14));
    }

    [Fact]
    public void ALongLoadingScreenOrANewTerritoryStartsAFreshQuestScriptWait()
    {
        var area = new QuestAreaSettle();
        var now = DateTime.UtcNow;
        Assert.False(area.Ready((180, 0), false, now));
        Assert.True(area.Ready((180, 0), false, now.AddSeconds(3)));
        Assert.False(area.Ready((180, 1), true, now.AddSeconds(5)));
        Assert.False(area.Ready((180, 1), true, now.AddSeconds(10)));
        Assert.False(area.Ready((180, 1), false, now.AddSeconds(20)));
        Assert.True(area.Ready((180, 1), false, now.AddSeconds(22)));
        Assert.False(area.Ready((129, 1), false, now.AddSeconds(23)));
        Assert.True(area.Ready((129, 1), false, now.AddSeconds(25)));
        Assert.False(area.Ready((0, 1), false, now.AddSeconds(26)));
        Assert.False(area.Ready((0, 1), false, now.AddSeconds(30)));
        Assert.False(area.Ready((129, 1), false, now.AddSeconds(31)));
    }

    [Fact]
    public void A_loading_screen_right_after_a_knock_out_is_the_way_home_until_the_next_one()
    {
        var loads = new AreaLoads();
        loads.Observe(loading: false, down: true, now: 100);
        // Raised where it lay, and off over a zone line a while later.
        loads.Observe(loading: false, down: false, now: 130);
        loads.Observe(loading: true, down: false, now: 131);
        Assert.False(loads.AfterKnockOut);

        loads.Observe(loading: false, down: true, now: 200);
        loads.Observe(loading: false, down: false, now: 202);
        loads.Observe(loading: true, down: false, now: 203);
        loads.Observe(loading: false, down: false, now: 215);
        Assert.True(loads.AfterKnockOut);

        loads.Observe(loading: true, down: false, now: 300);
        Assert.False(loads.AfterKnockOut);
    }
}
