using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

[Collection("Map building")]
public class NavYardRecordsTests
{
    [Fact]
    public void ReorderingAndSubGridNoiseLeaveTheVisitUnchangedButMovingOrRemovingADuplicateChangesIt()
    {
        var ward = new YardVisit(340, 0, 2);
        var first = new YardRecord(218, new Vector3(10, 15, 20), 1.812f);
        var second = new YardRecord(66, Vector3.Zero, 0);
        var hash = YardSnapshot.Fingerprint(ward, [first, second, first]);
        var noise = first with { Position = new(10.004f, 15, 20), Rotation = 1.8121f };
        Assert.Equal(hash, YardSnapshot.Fingerprint(ward, [second, noise, noise]));
        Assert.NotEqual(hash, YardSnapshot.Fingerprint(ward, [first, second]));
        Assert.NotEqual(hash, YardSnapshot.Fingerprint(ward, [first, second, first with { Position = new(10.02f, 15, 20) }]));
        Assert.NotEqual(hash, YardSnapshot.Fingerprint(ward, [first, second, first with { Rotation = 1.814f }]));
        Assert.NotEqual(hash, YardSnapshot.Fingerprint(ward with { Ward = 1 }, [first, second, first]));
        Assert.NotEqual(hash, YardSnapshot.Fingerprint(ward with { Division = 1 }, [first, second, first]));
    }

    [Fact]
    public void ModelPartsFollowTheRecordedColliderYawAndKeepStableKeysWhenTheListIsReordered()
    {
        var table = new YardTable();
        table.Rows.Add(218, 204);
        table.Models.Add(204, [
            YardPart.Create(PieceShape.Mesh, "0204.pcb", Matrix4x4.Identity, 0x3004, 0xFFFF),
            YardPart.Create(PieceShape.Box, "", Matrix4x4.CreateTranslation(2, 0, 0), 0x3005, ulong.MaxValue)]);
        using var stream = new MemoryStream();
        table.Write(stream);
        stream.Position = 0;
        table = YardTable.Read(stream);
        var at = new Vector3(-726.5f, 25, -629.28125f);
        var record = new YardRecord(218, at, 1.812f);
        var other = record with { Position = at + Vector3.UnitZ };
        var first = table.Place([record, record, other]);
        var second = table.Place([other, record, record]);
        Assert.Equal(first.ToArray(), second.ToArray());
        Assert.Equal(6, first.Select(x => x.Key).Distinct().Count());
        var mesh = first.First(p => p.Shape == PieceShape.Mesh);
        Assert.Equal(ColliderOrigin.Live, mesh.Origin);
        Assert.Equal("0204.pcb", mesh.Path);
        Assert.Equal(0x3004UL, mesh.MaterialId);
        Assert.Equal(0xFFFFUL, mesh.MaterialMask);
        Assert.Equal(at, mesh.World.Translation);
        // The live probe measured atan2(M13,M11) = -1.812 for a record whose rotation was +1.812.
        Assert.Equal(-1.812f, MathF.Atan2(mesh.World.M13, mesh.World.M11), 4);
        var box = first.First(p => p.Shape == PieceShape.Box);
        Assert.Equal(-727.0f, box.World.Translation.X, 1);
        Assert.Equal(-631.22f, box.World.Translation.Z, 2);
        Assert.Empty(table.Place([new YardRecord(999, at, 0)]));
    }

    [Fact]
    public void TheShippedTableResolvesTheProbedCollisionFileAndWardsSimpleShapes()
    {
        var table = ShippedTable();
        var piece = Assert.Single(table.Place([new YardRecord(218, Vector3.Zero, 0)]));
        Assert.Equal("bgcommon/hou/outdoor/general/0204/collision/gar_b0_m0204.pcb", piece.Path);
        Assert.Equal(Matrix4x4.Identity, piece.World);
        var box = Assert.Single(table.Place([new YardRecord(6, Vector3.Zero, 0)]));
        Assert.Equal(PieceShape.Box, box.Shape);
        Assert.True(box.World.M22 > 1 && box.World.M33 < .3f);
        Assert.Contains(table.Models.Values, parts => parts.Any(p => p.Shape == PieceShape.Cylinder));
    }

    [Theory]
    [InlineData(275u)] // Garden Gate
    [InlineData(357u)] // Gardener's Gate from the Lavender Beds probe
    public void TheStreetAndPlotAreJoinedThroughAnOpeningGateUnlessFurnitureBlocksIt(uint row)
    {
        var table = ShippedTable();
        var visit = new YardVisit(340, 0, 2);
        var gate = new YardRecord(row, new(-718.85f, 23.50f, -580.23f), -2.0071f);
        var world = Matrix4x4.CreateRotationY(gate.Rotation) * Matrix4x4.CreateTranslation(gate.Position);
        var forward = Vector3.TransformNormal(Vector3.UnitZ, world);
        var floor = NavTestFiles.FloorPcb(-2.2f, -12, 2.2f, 12, 0);
        // Stand-ins for the fixed posts. The only route across this floor goes between them.
        var box = UnitShapes.Box;
        Vector3 Post(int index, int side) => box.Vertices[index] * new Vector3(.65f, 1.5f, .3f) + new Vector3(side * 1.85f, 1.5f, 0);
        var posts = NavTestFiles.Pcb(0x7004, (from side in new[] { -1, 1 }
            from face in box.Indices.Chunk(3) select (Post(face[0], side), Post(face[1], side), Post(face[2], side))).ToArray());
        var mesh = Assert.Single(table.Place([gate]), p => p.Shape == PieceShape.Mesh);
        using var maps = new NavMaps(new MapEnvironment
        {
            Files = path => path == "street.pcb" ? floor : path == mesh.Path ? posts : null,
            Plan = new WorkerPlan(1, ThreadPriority.Normal, false),
        }) { Enabled = true };
        YardSnapshot Yard(params YardRecord[] records) => new(visit, YardSnapshot.Fingerprint(visit, records), records, table);
        maps.Enter(new ZoneLayout
        {
            Territory = visit.Territory, OutdoorWard = true, Yard = Yard(gate),
            Pieces = [new(PieceShape.Mesh, "street.pcb", world, 0, 0, ColliderOrigin.Terrain, 1)],
        }, gate.Position);
        CheckCrossing(true);

        // A separate furnishing with a fixed, three-yalm-wide box spans the same opening.
        maps.RefreshYard(Yard(gate, gate with { Id = 286 }), gate.Position);
        CheckCrossing(false);

        void CheckCrossing(bool open)
        {
            Assert.True(maps.WaitSettled(TimeSpan.FromSeconds(20)));
            var ground = maps.Ground!;
            var walk = new NavRules { Links = GroundLinkUse.WalkOver };
            foreach (var direction in new[] { forward, -forward })
            {
                var from = gate.Position - 7 * direction;
                var to = gate.Position + 7 * direction;
                Assert.Equal(open, ground.FindPath(from, to, rules: walk).End == PathEnd.Complete);
                var drawsOtherSide = false;
                ground.JoinedAround(from, 40, 3000, (corners, _) =>
                {
                    foreach (var corner in corners)
                        if (Vector3.Dot(corner - gate.Position, direction) > 5) drawsOtherSide = true;
                });
                Assert.Equal(open, drawsOtherSide);
            }
        }
    }

    private static YardTable ShippedTable([CallerFilePath] string source = "")
    {
        using var file = File.OpenRead(Path.Combine(Path.GetDirectoryName(source)!, "..", "Provenance", "Resources", "yard-colliders.json"));
        return YardTable.Read(file);
    }
}
