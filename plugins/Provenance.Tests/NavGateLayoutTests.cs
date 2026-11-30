using System;
using System.Numerics;
using System.Collections.Generic;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

public class NavGateLayoutTests
{
    [Fact]
    public void AQuestBoxFollowsItsColliderAndATownDoorBoxIsAlwaysClear()
    {
        const ulong gateMaterial = 0x7400;
        Assert.True(LayoutGates.BoxPresent(true, gateMaterial, true, false));
        Assert.False(LayoutGates.BoxPresent(true, gateMaterial, false, false));
        Assert.False(LayoutGates.BoxPresent(false, gateMaterial, true, false));
        Assert.False(LayoutGates.BoxPresent(true, gateMaterial, true, true));
        Assert.False(LayoutGates.BoxPresent(true, 0x7004, true, true));
        Assert.True(LayoutGates.BoxPresent(true, 0x7004, false, false));
    }

    [Fact]
    public void VerifiedPlotGateCrossesTheNarrowAxisOfItsFixedThresholdInBothDirections()
    {
        const string plot = "bg/hou/sgho_s1h1_b1_door1.sgb";
        var threshold = Matrix4x4.CreateScale(2f, 1f, .25f) * Matrix4x4.CreateRotationY(MathF.PI / 2)
            * Matrix4x4.CreateTranslation(40, 9, -12);
        var link = Assert.IsType<GroundLink>(LayoutGates.PlotDoor(plot, 42, true, threshold));
        Assert.Equal(LinkKind.Door, link.Kind);
        Assert.True(link.BothWays);
        Assert.Equal(42u, link.Id);
        Assert.True(link.From.X < 39 && link.To.X > 41 || link.To.X < 39 && link.From.X > 41);
        Assert.Equal(8f, link.From.Y, 3);
        Assert.Equal(-12f, link.To.Z, 3);
        Assert.Null(LayoutGates.PlotDoor(plot, 42, false, threshold));
        Assert.Null(LayoutGates.PlotDoor("bg/town/limsa_door1.sgb", 42, true, threshold));
        Assert.Null(LayoutGates.PlotDoor(plot, 42, true, default));
    }

    [Fact]
    public void ClosedQuestGateBoundsComeFromItsPresentCollisionPiecesOnly()
    {
        var scene = new ZoneScene.Builder();
        var mesh = scene.Mesh(new[] { Vector3.Zero, Vector3.UnitX, Vector3.One }, new[] { 0, 1, 2 });
        scene.Place(mesh, Matrix4x4.CreateTranslation(5, 6, 7), 14, origin: ColliderOrigin.Invisible);
        scene.Place(mesh, Matrix4x4.Identity, 14, origin: ColliderOrigin.Terrain);
        scene.Place(mesh, Matrix4x4.Identity, 84, origin: ColliderOrigin.Part);
        var layout = new ZoneLayout { QuestGatePieces = new HashSet<ulong> { 14, 99 } };
        Assert.Equal(new Box3(new(5, 6, 7), new(6, 7, 8)), Assert.Single(layout.ClosedGates(scene.Build())));
    }

    [Fact]
    public void ALeafUsesItsRestPoseBesideTheThresholdAndNestedDoorsHaveTheirOwnIds()
    {
        var group = Matrix4x4.CreateTranslation(80, 12, 10);
        var localLeaf = Matrix4x4.CreateTranslation(1, 0, 0);
        var worldLeaf = localLeaf * group;
        var threshold = Matrix4x4.CreateScale(2, 1, .25f) * group;
        Assert.Equal(worldLeaf, LayoutGates.LeafAtThreshold(localLeaf, group, threshold));
        Assert.Equal(worldLeaf, LayoutGates.LeafAtThreshold(worldLeaf, group, threshold));
        Assert.Null(LayoutGates.LeafAtThreshold(Matrix4x4.CreateTranslation(900, 0, 0), group, threshold));
        Assert.Equal(42u, LayoutGates.DoorId(42ul << 32));
        Assert.NotEqual(LayoutGates.DoorId(42ul << 32 | 1), LayoutGates.DoorId(42ul << 32 | 2));
    }

    [Fact]
    public void APartlyLoadedPlotGateKeepsItsFixedBarrierWithoutExposingACrossing()
    {
        const string mist = "bg/ffxiv/sea_s1/shared/for_hou/sgho_s1h1_b1_door1.sgb";
        var group = Matrix4x4.CreateRotationY(.7f) * Matrix4x4.CreateTranslation(90, 5, -30);
        var threshold = Matrix4x4.CreateScale(3.553712f, 3.002425f, .1156616f) * Matrix4x4.CreateTranslation(0, 2.729477f, 0) * group;
        var missingBox = LayoutGates.PlanPlotDoor(mist, 77, 2, 2, default, group);
        Assert.Null(missingBox.Crossing);
        Assert.Equal(threshold, missingBox.Block);
        var missingLeaf = LayoutGates.PlanPlotDoor(mist, 77, 2, 1, threshold, group);
        Assert.Null(missingLeaf.Crossing);
        Assert.Equal(threshold, missingLeaf.Block);
        Assert.Equal(threshold, LayoutGates.PlanPlotDoor(mist, 77, 0, 0, default, group).Block);
        var ready = LayoutGates.PlanPlotDoor(mist, 77, 2, 2, threshold, group);
        Assert.NotNull(ready.Crossing);
        Assert.Null(ready.Block);
        const string other = "bg/hou/sgho_another_door1.sgb";
        Assert.Equal(threshold, LayoutGates.PlanPlotDoor(other, 9, 1, 0, threshold, group).Block);
        Assert.True(LayoutGates.PlanPlotDoor(other, 9, 1, 0, default, null).Unresolved);
        Assert.False(LayoutGates.PlanPlotDoor(other, 9, 0, 0, default, null).Unresolved);
    }

    [Fact]
    public void ABlockedPlotIsRecheckedUnderTheSameKeyUntilBothLeavesAreReady()
    {
        const string mist = "bg/ffxiv/sea_s1/shared/for_hou/sgho_s1h1_b1_door1.sgb";
        var group = Matrix4x4.CreateTranslation(-40, 8, 10);
        var box = Matrix4x4.CreateScale(3, 2, .12f) * group;
        var loading = LayoutGates.PlanPlotDoor(mist, 77, 2, 1, box, group);
        var ready = LayoutGates.PlanPlotDoor(mist, 77, 2, 2, box, group);
        var place = new PlotGateSource(false, 77ul << 32, mist);
        var completed = new PlotGateSource(true, 92ul << 32, mist);
        var observed = loading;
        var checks = new List<PlotGateSource>();
        bool Read(PlotGateSource gate)
        {
            checks.Add(gate);
            return observed.Crossing.HasValue;
        }
        var watch = new LoadingPlotGates();
        watch.Watch(place, loading);
        watch.Watch(completed, ready);
        Assert.False(watch.AnyReady(Read));
        observed = ready;
        Assert.True(watch.AnyReady(Read));
        // If the layout refresh failed, the gate must still be picked up on a later pass.
        Assert.True(watch.AnyReady(Read));
        var refreshed = new LoadingPlotGates();
        refreshed.Watch(place, ready);
        Assert.False(refreshed.AnyReady(Read));
        Assert.Equal(new[] { place, place, place }, checks);
    }
}
