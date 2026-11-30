using System.Linq;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

public class NavWardProbeTests
{
    [Fact]
    public void ReorderedRecordsKeepFiveComparableObjectsAndShowSubGridDrift()
    {
        var old = Enumerable.Range(1, 10).Select(i => new YardRecord(20, new Vector3(i * 2, 1, 0), 0.6f)).ToArray();
        var sample = WardProbe.Sample(old);
        var fresh = old.Reverse().Select(r => r with { Position = r.Position + new Vector3(0.001f, 0, 0) }).ToArray();
        var pairs = WardProbe.Match(sample, fresh);
        Assert.Equal(5, pairs.Count);
        Assert.All(pairs, pair =>
        {
            var next = Assert.IsType<YardRecord>(pair.New);
            Assert.NotEqual(pair.Old.Position.X, next.Position.X);
            Assert.Equal(pair.Old.Grid, next.Grid);
        });
    }

    [Fact]
    public void OnlyTheTilesTouchedByAChangedExteriorAreReported()
    {
        static WardFingerprint Capture(float x)
        {
            var layout = new ZoneLayout { Pieces = [new(PieceShape.Box, "bg/hou/dyna/wall", Matrix4x4.CreateTranslation(x, 1, 5), 0, 0, ColliderOrigin.Part, 42)] };
            var outside = new ZoneScene.Builder();
            outside.Floor(0, 0, 180, 16, 0);
            var index = outside.Mesh(LayoutShapes.Unit(PieceShape.Box)!);
            outside.Place(index, layout.Pieces[0].World, 42);
            return WardProbe.Fingerprints(layout, outside.Build(), ZoneFixes.Empty, CancellationToken.None);
        }
        var a = Capture(12);
        var b = Capture(75);
        Assert.Empty(WardProbe.Diff(a, a));
        var diff = WardProbe.Diff(a, b);
        Assert.NotEmpty(diff);
        Assert.All(diff, d => { Assert.True(d.Exterior); Assert.False(d.Other); });
        Assert.True(diff.Count < b.Tiles.Count);
    }
}
