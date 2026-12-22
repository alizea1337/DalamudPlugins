using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>Whole trips along a cliff path with a sharp bend and a crate on the way that the map doesn't know: planned, stuck, stepped aside and planned again on a real map.</summary>
public class NavCliffPathTests
{
    [Theory]
    [InlineData(false, 60)]
    [InlineData(false, 120)]
    [InlineData(true, 60)]
    [InlineData(true, 120)]
    public void ACrateNearTheBendOfACliffPathNeverSendsTheTripOverTheEdge(bool mounted, int fps)
    {
        var fell = new List<string>();
        var asides = 0;
        foreach (var width in new[] { 4f, 6f, 8f })
            foreach (var turn in new[] { 20, 45, 135 })
                foreach (var bend in new[] { -90, 90 })
                {
                    var path = new CliffPath(width / 2, turn, bend);
                    using var map = path.Map();
                    foreach (var crate in new[] { -1.5f, 0f, 1.5f })
                        for (var seed = 1; seed <= 3; seed++)
                        {
                            var trip = Travel(path, map, crate, seed, mounted, fps, out var off);
                            asides += trip.Asides;
                            if (off is { } at) fell.Add($"{width} wide, turned {turn}, bend {bend}, crate {crate}, seed {seed}: at {at} after {trip.Asides} steps aside");
                        }
                }
        Assert.Empty(fell);
        Assert.True(asides > 80, $"only {asides} steps aside: the crate isn't on the way");
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(120)]
    public void ASlideRightAfterTheNewWayNeverEndsOverTheEdgeEither(int fps)
    {
        var path = new CliffPath(3, 70, -90);
        using var map = path.Map();
        var trip = Travel(path, map, 0, 2, false, fps, out var off);
        Assert.True(off == null, $"over the edge at {off} after {trip.Asides} steps aside");
    }

    [Theory]
    [InlineData(60)]
    [InlineData(120)]
    public void AMountNeverCutsATightBendOfACliffPathOverTheEdge(int fps)
    {
        var fell = new List<string>();
        foreach (var turn in new[] { 10, 80, 100 })
            foreach (var bend in new[] { -105, 105 })
            {
                var path = new CliffPath(2.5f, turn, bend);
                using var map = path.Map();
                for (var seed = 1; seed <= 3; seed++)
                    if (Travel(path, map, null, seed, mounted: true, fps, out var off).Phase != TripPhase.Done)
                        fell.Add($"turned {turn}, bend {bend}, seed {seed}: at {off}");
            }
        Assert.Empty(fell);
    }

    /// <summary>A trip along the path, the crate this far past the bend along the planned way (before it: negative; null: no crate). The trip, and where it left the path.</summary>
    private static Trip Travel(CliffPath path, GroundMap map, float? crate, int seed, bool mounted, int fps, out Vector3? off)
    {
        var maps = new LoadedTripMaps(map, null, ZoneFixes.Empty);
        var (at, facing, t) = (path.Along(-22), 0f, 0.0);
        var trip = new Trip(new TripRequest(at, path.Along(22), 1, false, false, mounted, false, false), seed, map.Walkable, groundTo: map.WalkableTo);
        trip.Begin(0);
        TripPlan Plan() => TripPlanner.Plan(maps, trip.Departing(trip.Request, at, mounted, false, false), CancellationToken.None, null, trip.Variation).GetAwaiter().GetResult();
        var plan = Plan();
        trip.Planned(plan, 0);
        var (box, along) = On(plan.Legs[0].Points, path.Bend, crate ?? 0);
        var across = new Vector3(-along.Z, 0, along.X);
        // A yalm across, and the character's own width round it.
        bool Blocked(Vector3 p) => crate != null && MathF.Max(MathF.Abs(Vector3.Dot(p - box, along)), MathF.Abs(Vector3.Dot(p - box, across))) < 0.8f;
        off = null;
        for (; !trip.Over && t < 100; t += 1.0 / fps)
        {
            var order = trip.Tick(new TripSense(t, at, facing, mounted, false, false, false, MayLearn: true));
            if (order.Replan)
            {
                trip.ReleaseQuery(t);
                trip.Planned(Plan(), t);
            }
            if (!order.Move) continue;
            var step = Heading.Direction(order.Heading) * ((mounted ? 12f : 6f) * (order.Creep ? Trip.CreepInput : 1f) / fps);
            // Against the crate it slides on along its side.
            var slides = new[] { step, along * Vector3.Dot(step, along), across * Vector3.Dot(step, across), Vector3.Zero };
            at += slides.First(s => s == Vector3.Zero || !Blocked(at + s));
            facing = order.Heading;
            if (path.Has(at)) continue;
            off = at;
            break;
        }
        return trip;
    }

    /// <summary>The spot this far along a way past its point nearest the bend, and the way's direction there.</summary>
    private static (Vector3 At, Vector3 Along) On(IReadOnlyList<Vector3> way, Vector3 bend, float past)
    {
        var spots = new List<(Vector3 At, Vector3 Along)>();
        for (var i = 1; i < way.Count; i++)
        {
            var piece = way[i] - way[i - 1];
            for (var d = 0f; d < piece.Length(); d += 0.1f) spots.Add((way[i - 1] + Vector3.Normalize(piece) * d, Vector3.Normalize(piece with { Y = 0 })));
        }
        var nearest = Enumerable.Range(0, spots.Count).MinBy(i => Vector3.Distance(spots[i].At, bend));
        return spots[nearest + (int)MathF.Round(past * 10)];
    }

    /// <summary>All ground within <paramref name="half"/> yalms of a line 30 yalms long to the bend and as long again past it; its map.</summary>
    private sealed record CliffPath(float Half, int Turn, int Angle)
    {
        public Vector3 Bend { get; } = new(100, 0, 100);

        private Vector3 Way(int degrees) => new(MathF.Cos(degrees * MathF.PI / 180), 0, MathF.Sin(degrees * MathF.PI / 180));

        public Vector3 Along(float past) => Bend + Way(past < 0 ? Turn : Turn + Angle) * past;

        public bool Has(Vector3 at)
        {
            float Off(Vector3 end)
            {
                var way = end - Bend;
                return Vector3.Distance(at, Bend + way * Math.Clamp(Vector3.Dot(at - Bend, way) / way.LengthSquared(), 0, 1));
            }
            return MathF.Min(Off(Along(-30)), Off(Along(30))) <= Half;
        }

        public GroundMap Map()
        {
            var scene = new ZoneScene.Builder();
            void Face(IReadOnlyList<Vector3> corners)
                => scene.Place(scene.Mesh(corners.ToArray(), Enumerable.Range(1, corners.Count - 2).SelectMany(i => new[] { 0, i + 1, i }).ToArray()), Matrix4x4.Identity);
            foreach (var (from, to) in new[] { (Along(-30), Bend), (Bend, Along(30)) })
            {
                var way = Vector3.Normalize(to - from);
                var side = new Vector3(-way.Z, 0, way.X) * Half;
                Face([from - side, to - side, to + side, from + side]);
            }
            Face(Enumerable.Range(0, 24).Select(i => Bend + Way(i * 15) * Half).ToArray());
            return NavGroundTests.BuildAll(scene.Build(), GroundSettings.Game);
        }
    }
}
