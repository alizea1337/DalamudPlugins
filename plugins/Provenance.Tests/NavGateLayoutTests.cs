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
        Assert.False(watch.AnyReady(Read, TimeSpan.Zero, Vector3.Zero, _ => { }));
        observed = ready;
        Assert.True(watch.AnyReady(Read, TimeSpan.Zero, Vector3.Zero, _ => { }));
        // If the layout refresh failed, the gate must still be picked up on a later pass.
        Assert.True(watch.AnyReady(Read, TimeSpan.Zero, Vector3.Zero, _ => { }));
        var refreshed = new LoadingPlotGates();
        refreshed.Watch(place, ready);
        Assert.False(refreshed.AnyReady(Read, TimeSpan.Zero, Vector3.Zero, _ => { }));
        Assert.Equal(new[] { place, place, place }, checks);
    }

    [Fact]
    public void Missing_placement_disables_even_a_previously_mapped_ward_until_the_visit_changes()
    {
        var visit = new WardGateReads();
        var a = new YardVisit(340, 1, 1);
        Assert.True(visit.Enter(a));
        visit.Mapped();
        visit.Missing(TimeSpan.Zero);
        Assert.True(visit.CanRead(TimeSpan.FromSeconds(14)));
        Assert.False(visit.CanRead(TimeSpan.FromSeconds(15)));
        Assert.False(visit.Enter(a));
        Assert.False(visit.CanRead(TimeSpan.FromSeconds(60)));
        Assert.True(visit.Enter(a with { Ward = 2 }));
        Assert.True(visit.CanRead(TimeSpan.FromSeconds(61)));
        visit.Mapped();
        Assert.True(visit.CanRead(TimeSpan.FromSeconds(120)));
    }

    [Fact]
    public void Closed_plots_share_a_visit_budget_across_refreshes_and_recheck_on_approach()
    {
        var gates = new LoadingPlotGates();
        var local = new PlotGateSource(false, 77, "plot");
        var global = local with { Global = true };
        var block = new LayoutGates.PlotPlacement(null, Matrix4x4.Identity);
        var snapshot = new LoadingPlotGates();
        snapshot.Watch(local, block);
        snapshot.Watch(global, block);
        var checks = new List<PlotGateSource>();
        var expired = new List<PlotGateSource>();
        bool Check(PlotGateSource gate) { checks.Add(gate); return false; }
        var far = new Vector3(100, 0, 0);
        gates.Refresh(snapshot, TimeSpan.Zero);
        gates.AnyReady(Check, TimeSpan.FromSeconds(1), far, expired.Add);
        Assert.Equal(new[] { local, global }, checks);
        gates.Refresh(snapshot, TimeSpan.FromSeconds(29));
        gates.AnyReady(Check, TimeSpan.FromSeconds(30), far, expired.Add);
        gates.AnyReady(Check, TimeSpan.FromSeconds(32), far, expired.Add);
        Assert.Equal(2, checks.Count);
        Assert.Equal(2, expired.Count);
        gates.AnyReady(Check, TimeSpan.FromSeconds(40), Vector3.Zero, expired.Add);
        gates.AnyReady(Check, TimeSpan.FromSeconds(42), Vector3.Zero, expired.Add);
        Assert.Equal(4, checks.Count);
    }

    [Fact]
    public void Unlocated_solid_gate_disables_the_ward_only_when_no_validated_box_exists()
    {
        const string mist = "bg/ffxiv/sea_s1/shared/for_hou/sgho_s1h1_b1_door1.sgb";
        var world = Matrix4x4.CreateTranslation(80, 5, -12);
        var threshold = Matrix4x4.CreateScale(2, 1, .2f) * world;
        Assert.Equal(threshold, LayoutGates.PlanPlotDoor(mist, 7, 2, 0, threshold, null).Block);
        var measured = LayoutGates.PlanPlotDoor(mist, 7, 2, 0, default, world);
        Assert.NotNull(measured.Block);
        Assert.False(measured.Unresolved);
        var unknown = LayoutGates.PlanPlotDoor(mist, 7, 2, 0, default, null);
        Assert.True(unknown.Unresolved);
        Assert.Null(unknown.Block);
        Assert.Null(unknown.Crossing);
        var reads = new WardGateReads();
        reads.Enter(new YardVisit(340, 1, 1));
        reads.Missing(TimeSpan.Zero);
        Assert.False(reads.CanRead(TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public void The_same_plot_in_another_ward_gets_a_fresh_thirty_second_retry_budget()
    {
        var reads = new WardGateReads();
        var ward = new YardVisit(340, 1, 1);
        var source = new PlotGateSource(false, 77, "plot");
        var snapshot = new LoadingPlotGates();
        snapshot.Watch(source, new LayoutGates.PlotPlacement(null, Matrix4x4.Identity));
        var far = new Vector3(100, 0, 0);
        var expired = new List<PlotGateSource>();

        reads.Enter(ward);
        reads.LoadingPlots.Refresh(snapshot, TimeSpan.Zero);
        reads.Enter(ward);
        reads.LoadingPlots.Refresh(snapshot, TimeSpan.FromSeconds(29));
        Assert.False(reads.LoadingPlots.AnyReady(_ => true, TimeSpan.FromSeconds(30), far, expired.Add));

        reads.Enter(ward with { Ward = 2 });
        reads.LoadingPlots.Refresh(snapshot, TimeSpan.FromSeconds(31));
        Assert.True(reads.LoadingPlots.AnyReady(_ => true, TimeSpan.FromSeconds(60), far, expired.Add));
        Assert.False(reads.LoadingPlots.AnyReady(_ => true, TimeSpan.FromSeconds(61), far, expired.Add));
        Assert.Equal(new[] { source, source }, expired);
    }


    [Fact]
    public void A_layout_gap_keeps_the_last_speculative_read_for_the_same_ward()
    {
        var reads = new WardGateReads();
        var ward = new YardVisit(340, 1, 1);
        var gate = new PlotGateSource(false, 77, "gate");
        reads.Enter(ward);
        reads.Missing(TimeSpan.Zero, gate);
        reads.ObserveHash(11);
        for (int i = 0; i < 9; i++)
        {
            reads.ObserveHash((ulong)(12 + i));
            Assert.True(reads.Retry(TimeSpan.FromSeconds(16 + i), _ => throw new Exception()));
        }
        reads.LayoutGap();
        Assert.False(reads.Enter(ward));
        Assert.False(reads.Retry(TimeSpan.FromSeconds(25), _ => throw new Exception()));
        Assert.True(reads.Retry(TimeSpan.FromSeconds(54), _ => throw new Exception()));
        reads.ObserveHash(99);
        Assert.False(reads.Retry(TimeSpan.FromSeconds(90), _ => GateLookup.Unplaced));
        Assert.True(reads.Enter(ward with { Ward = 2 }));
        reads.Missing(TimeSpan.FromSeconds(90), gate);
        Assert.True(reads.Retry(TimeSpan.FromSeconds(135), _ => throw new Exception()));
    }


    [Theory]
    [InlineData(false, null, null, false)]
    [InlineData(true, null, null, true)]
    [InlineData(true, false, "plot", true)]
    [InlineData(true, true, null, false)]
    [InlineData(true, true, "replacement", true)]
    public void Only_a_settled_source_table_can_confirm_a_plot_was_removed_or_replaced(bool readable, bool? active, string? path, bool changed)
    {
        var gate = new PlotGateSource(true, 77, "plot");
        Assert.Equal(changed ? GateLookup.Changed : GateLookup.Unreadable, gate.Identify(readable, active, path));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void A_brief_approach_to_an_expired_gate_is_kept_until_its_read(int freshGates)
    {
        var gates = new LoadingPlotGates();
        var old = new LoadingPlotGates();
        var current = new LoadingPlotGates();
        var far = new Vector3(100, 0, 0);
        var distant = new LayoutGates.PlotPlacement(null, Matrix4x4.CreateTranslation(far));
        var target = new PlotGateSource(true, 99, "target");
        for (ulong i = 0; i < (ulong)freshGates; i++)
            current.Watch(new(false, i, "fresh"), distant);
        for (ulong i = 0; i < 12; i++)
        {
            var gate = new PlotGateSource(false, i, "old");
            old.Watch(gate, distant);
            current.Watch(gate, distant);
        }
        var nearby = new LayoutGates.PlotPlacement(null, Matrix4x4.Identity);
        old.Watch(target, nearby);
        current.Watch(target, nearby);
        gates.Refresh(old, TimeSpan.Zero);
        gates.Refresh(current, TimeSpan.FromSeconds(31));
        var checks = new List<PlotGateSource>();
        var expired = new List<PlotGateSource>();
        bool Read(PlotGateSource source) { checks.Add(source); return false; }

        gates.AnyReady(Read, TimeSpan.FromSeconds(32), Vector3.Zero, expired.Add);
        Assert.Equal(13, expired.Count);
        if (freshGates == 0) Assert.Equal(new[] { target }, checks);
        else
        {
            Assert.Equal(4, checks.Count);
            Assert.All(checks, source => Assert.Equal("fresh", source.Path));
        }
        checks.Clear();
        gates.AnyReady(Read, TimeSpan.FromSeconds(34), -far, expired.Add);
        Assert.Equal(freshGates != 0, checks.Contains(target));
        Assert.InRange(checks.Count, 0, 4);
        Assert.Equal(13, expired.Count);
    }
}
