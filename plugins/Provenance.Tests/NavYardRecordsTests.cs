using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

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
        static string Shipped([CallerFilePath] string source = "") =>
            Path.Combine(Path.GetDirectoryName(source)!, "..", "Provenance", "Resources", "yard-colliders.json");
        using var file = File.OpenRead(Shipped());
        var table = YardTable.Read(file);
        var piece = Assert.Single(table.Place([new YardRecord(218, Vector3.Zero, 0)]));
        Assert.Equal("bgcommon/hou/outdoor/general/0204/collision/gar_b0_m0204.pcb", piece.Path);
        Assert.Equal(Matrix4x4.Identity, piece.World);
        var box = Assert.Single(table.Place([new YardRecord(6, Vector3.Zero, 0)]));
        Assert.Equal(PieceShape.Box, box.Shape);
        Assert.True(box.World.M22 > 1 && box.World.M33 < .3f);
        Assert.Contains(table.Models.Values, parts => parts.Any(p => p.Shape == PieceShape.Cylinder));
    }
}
