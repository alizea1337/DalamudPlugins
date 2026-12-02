using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

[Collection("Map building")]
public class NavQuestGateRefreshTests
{
    [Fact]
    public void AClosedGateStaysKnownWhileTheSameZoneIsReadAgain()
    {
        var wait = TimeSpan.FromSeconds(10);
        var floor = NavTestFiles.FloorPcb(0, 0, 32, 16, 0);
        using var reading = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var hold = false;
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = _ => { if (Volatile.Read(ref hold)) { reading.Set(); release.Wait(wait); } return floor; },
            Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
        }) { Enabled = true };
        var zone = new ZoneLayout
        {
            Territory = 128, QuestGatePieces = new HashSet<ulong> { 7 },
            Pieces =
            [
                new(PieceShape.Mesh, "floor.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1),
                new(PieceShape.Box, "", Matrix4x4.CreateScale(1, 4, 4) * Matrix4x4.CreateTranslation(8, 1, 8), 0, 0, ColliderOrigin.Part, 7),
            ],
        };
        var near = new Vector3(6, 0, 8);
        var goal = new Vector3(12, 0, 8);
        maps.Enter(zone, near);
        Assert.True(maps.WaitSettled(wait));
        Assert.True(maps.QuestGateAhead(near, goal));
        var before = new NavTripMaps(maps);
        var side = Vector3.UnitZ * 5;
        Assert.True(before.GroundTurnClear(near + side, goal + side));
        Volatile.Write(ref hold, true);
        try
        {
            maps.Refresh(zone, near);
            Assert.True(reading.Wait(wait));
            Assert.True(maps.QuestGateAhead(near, goal));
            Assert.False(before.GroundTurnClear(near + side, goal + side));
            Assert.False(new NavTripMaps(maps).GroundTurnClear(near + side, goal + side));
        }
        finally { release.Set(); }
        Assert.True(maps.WaitSettled(wait));
        Assert.True(maps.QuestGateAhead(near, goal));
        Assert.True(new NavTripMaps(maps).GroundTurnClear(near + side, goal + side));
    }
}
