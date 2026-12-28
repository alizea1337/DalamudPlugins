using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;
using Xunit.Abstractions;

namespace Provenance.Tests;

/// <summary>
/// What the any-angle search itself doesn't know (water, learned spots, shipped costs, a line to keep away from, slopes): by today's price
/// its way is never dearer than Detour's.
/// </summary>
public class NavPolyanyaPriceTests(ITestOutputHelper output)
{
    /// <summary>Today's price of a way, worked out here from the map's polygons and the rules' own answers.</summary>
    private sealed class Prices
    {
        private readonly List<Vector2[]> dry = new(), avoided = new();
        private readonly NavRules? rules;

        public Prices(GroundMap map, NavRules? rules)
        {
            this.rules = rules;
            var samples = rules?.Avoid?.Samples().Select(p => new Vector2(p.X, p.Z)).ToArray() ?? [];
            foreach (var tile in map.Tiles())
                map.Tile(tile)!.Polygons((corners, flags) =>
                {
                    var ring = corners.ToArray().Select(c => new Vector2(c.X, c.Z)).ToArray();
                    if ((flags & GroundFlags.Swim) == 0 && corners[0].Y > -1) dry.Add(ring); // The pools' beds lie at -4.
                    if (samples.Any(p => Length(p, p + new Vector2(0.02f, 0), ring) > 0)) avoided.Add(ring);
                });
        }

        /// <summary>What of it has dry ground on neither side: along the shore it is walked, along a wall in the water it is not.</summary>
        public double Swum(GroundPath path)
        {
            var sum = 0.0;
            foreach (var (a, b, aside) in Steps(path))
                sum += Vector2.Distance(a, b) - Math.Max(dry.Sum(ring => Length(a + aside, b + aside, ring)), dry.Sum(ring => Length(a - aside, b - aside, ring)));
            return sum;
        }

        public double Of(GroundPath path)
        {
            var price = path.RoutingCost + (NavPolyanyaTests.Small.SwimCost - 1) * Swum(path);
            if (rules?.Avoid is not { } line) return price;
            for (var i = 1; i < path.Corners.Count; i++) price += line.Extra(path.Corners[i - 1], path.Corners[i]);
            return price + AvoidLine.Factor * Over(path, avoided);
        }

        private static double Over(GroundPath path, List<Vector2[]> rings)
            => Steps(path).Sum(s => Math.Min(rings.Sum(ring => Length(s.A + s.Aside, s.B + s.Aside, ring)), rings.Sum(ring => Length(s.A - s.Aside, s.B - s.Aside, ring))));

        /// <summary>The way's steps seen from above, each with a hair's breadth to its side.</summary>
        private static IEnumerable<(Vector2 A, Vector2 B, Vector2 Aside)> Steps(GroundPath path)
        {
            for (var i = 1; i < path.Corners.Count; i++)
            {
                Vector2 a = new(path.Corners[i - 1].X, path.Corners[i - 1].Z), b = new(path.Corners[i].X, path.Corners[i].Z);
                if (Vector2.Distance(a, b) > 0.02f) yield return (a, b, Vector2.Normalize(new(a.Y - b.Y, b.X - a.X)) * 0.005f);
            }
        }

        /// <summary>How much of a line lies in a convex ring, whichever way round it runs.</summary>
        private static double Length(Vector2 a, Vector2 b, Vector2[] ring)
        {
            static double Cross(Vector2 u, Vector2 v) => (double)u.X * v.Y - (double)u.Y * v.X;
            var area = 0.0;
            for (var i = 0; i < ring.Length; i++) area += Cross(ring[i], ring[(i + 1) % ring.Length]);
            double from = 0, to = 1;
            for (var i = 0; i < ring.Length; i++)
            {
                var (p, q) = (ring[i], ring[(i + 1) % ring.Length]);
                double at = Math.Sign(area) * Cross(q - p, a - p), then = Math.Sign(area) * Cross(q - p, b - p);
                if (at < 0 && then < 0) return 0;
                if (at < 0) from = Math.Max(from, at / (at - then));
                else if (then < 0) to = Math.Min(to, at / (at - then));
            }
            return Math.Max(0, to - from) * Vector2.Distance(a, b);
        }
    }

    /// <summary>Asks for both ways between drawn points; how many of the new ones are cheaper by a yalm or more, and how many came from Detour.</summary>
    private (int Ways, int Cheaper, int Detours) Compare(GroundMap map, Func<Vector3, Vector3, NavRules?> rulesFor, int seed, int pairs = 60, Func<GroundPath, bool>? counts = null)
    {
        var reference = new WayReference(map, y => y < 1);
        var random = new Random(seed);
        int ways = 0, cheaper = 0, detours = 0;
        for (var i = 0; i < pairs; i++)
        {
            var (from, to) = (reference.Draw(random), reference.Draw(random));
            var rules = rulesFor(from, to);
            map.WaySearch = WaySearch.Detour;
            var before = map.FindPath(from, to, 0.5f, 2f, rules);
            map.WaySearch = WaySearch.Polyanya;
            var now = map.FindPath(from, to, 0.5f, 2f, rules);

            Assert.Equal(before.End, now.End);
            if (!before.IsComplete) continue;
            Assert.Equal(before.Corners[^1], now.Corners[^1]);
            var prices = new Prices(map, rules);
            var (old, price) = (prices.Of(before), prices.Of(now));
            Assert.True(before.CrossesRepeatedSpot || !now.CrossesRepeatedSpot, $"seed {seed}: {from} to {to}: across a spot Detour's way goes round");
            if (before.CrossesRepeatedSpot == now.CrossesRepeatedSpot) Assert.True(price <= old + 0.02, $"seed {seed}: {from} to {to}: {price:0.000} where Detour's costs {old:0.000}");
            if (counts?.Invoke(now) == false) continue;
            ways++;
            if (price < old - 1) cheaper++;
            if (now.SearchCost == null) detours++;
        }
        output.WriteLine($"seed {seed}: {ways} ways, {cheaper} cheaper by a yalm, {detours} are Detour's");
        return (ways, cheaper, detours);
    }

    /// <summary>A floor with pools in it, 8 yalms square and more where they meet, and posts and boxes.</summary>
    private static ZoneScene Pools(int seed)
    {
        var random = new Random(seed);
        var builder = new ZoneScene.Builder();
        for (var z = 0; z < 56; z += 8)
            for (var x = 0; x < 56; x += 8)
                if (random.Next(3) == 0) builder.Floor(x, z, x + 8, z + 8, -0.2f, Surfaces.Water).Floor(x, z, x + 8, z + 8, -4);
                else builder.Floor(x, z, x + 8, z + 8, 0);
        for (var i = 0; i < 25; i++)
        {
            Vector3 at = new(2 + 50 * random.NextSingle(), -4, 2 + 50 * random.NextSingle());
            builder.Block(at, at + new Vector3(0.4f + 4 * random.NextSingle(), 7, 0.4f + 3 * random.NextSingle()));
        }
        return builder.Build();
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4)]
    public void WithWaterInTheWayItIsNeverDearerThanDetours(int seed)
    {
        using var map = NavPolyanyaTests.Map(Pools(seed), NavPolyanyaTests.Small);
        var prices = new Prices(map, null);
        var swims = 0;
        Compare(map, (_, _) => null, seed, counts: p => { if (prices.Swum(p) > 1) swims++; return true; });
        Assert.True(swims > 5, $"{swims}");
    }

    [Fact]
    public void APoolIsGoneRoundWhereThatIsCheaperAndSwumWhereItIsNot()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 10, 40, 0).Floor(22, 0, 32, 40, 0).Floor(10, 0, 22, 4, 0).Floor(10, 12, 22, 16, 0)
            .Floor(10, 4, 22, 12, -0.2f, Surfaces.Water).Floor(10, 4, 22, 12, -4)
            .Floor(10, 16, 22, 40, -0.2f, Surfaces.Water).Floor(10, 16, 22, 40, -4).Build();
        using var map = NavPolyanyaTests.Map(scene, NavPolyanyaTests.Small);
        var prices = new Prices(map, null);

        var round = map.FindPath(new(5, 0, 8), new(27, 0, 8));
        var over = map.FindPath(new(9, 0, 36), new(23, 0, 36));

        Assert.NotNull(round.SearchCost);
        Assert.True(prices.Swum(round) < 0.1 && round.Length > 23, $"{round}");
        Assert.NotNull(over.SearchCost);
        Assert.InRange(prices.Swum(over), 11, 13);
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3)]
    public void WithLearnedSpotsItIsNeverDearerThanDetours(int seed)
    {
        using var map = NavPolyanyaTests.Map(NavPolyanyaTests.Scattered(seed, 58, 60), NavPolyanyaTests.Small);
        var random = new Random(seed);
        var store = new LearnedStuck();
        for (var i = 0; i < 14; i++)
            for (var n = 0; n <= i % 2; n++)
                store.Fail(132, new(58 * random.NextSingle(), 0, 58 * random.NextSingle()), MathF.PI / 2 * (i % 4), StuckCause.BlockedWhereOpen, i + 1);
        var rules = new NavRules { Learned = new StuckRouteCosts(store.For(132, 20), 20) };

        Assert.True(Compare(map, (_, _) => rules, seed).Ways > 40);
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3)]
    public void SpotsOneGotStuckAtOverAndOverAreGoneRoundAsCheaplyAsDetourDoes(int seed)
    {
        // Open ground with little on it, so that its polygons are large: shutting the whole of one would be a long way round.
        using var map = NavPolyanyaTests.Map(NavPolyanyaTests.Scattered(seed, 58, 14), NavPolyanyaTests.Small);
        var gone = 0;

        Compare(map, (from, to) =>
        {
            if (map.FindPath(from, to, 0.5f, 2f) is not { IsComplete: true } first) return null;
            var store = new LearnedStuck();
            var (a, b) = (first.Corners[0], first.Corners[1]);
            for (var n = 1; n <= 3; n++) store.Fail(132, Vector3.Lerp(a, b, 0.5f), MathF.Atan2(b.X - a.X, b.Z - a.Z), StuckCause.BlockedWhereOpen, n);
            gone++;
            return new NavRules { Learned = new StuckRouteCosts(store.For(132, 4), 4) };
        }, seed);
        Assert.True(gone > 40);
    }

    [Fact]
    public void RoundASpotOneGotStuckAtOverAndOverItTakesDetoursWayWhereThatIsShorter()
    {
        // Here Detour comes round the spot in 13 yalms; the ways the any-angle search knows round it take 17.
        using var map = NavPolyanyaTests.Map(NavPolyanyaTests.Scattered(60, 58, 60), NavPolyanyaTests.Small);
        Vector3 from = new(12.154333f, 0.1f, 35.321774f), to = new(18.257404f, 0.1f, 43.5561f);
        var first = map.FindPath(from, to, 0.5f, 2f);
        var (a, b) = (first.Corners[0], first.Corners[1]);
        var store = new LearnedStuck();
        for (var n = 1; n <= 3; n++) store.Fail(132, Vector3.Lerp(a, b, 0.5f), MathF.Atan2(b.X - a.X, b.Z - a.Z), StuckCause.BlockedWhereOpen, n);
        var rules = new NavRules { Learned = new StuckRouteCosts(store.For(132, 4), 4) };
        var prices = new Prices(map, rules);

        map.WaySearch = WaySearch.Detour;
        var before = map.FindPath(from, to, 0.5f, 2f, rules);
        map.WaySearch = WaySearch.Polyanya;
        var now = map.FindPath(from, to, 0.5f, 2f, rules);

        Assert.False(now.CrossesRepeatedSpot);
        Assert.InRange(prices.Of(now), 10, prices.Of(before) + 0.02);
    }

    /// <summary>Rough ground: three yalms more for every one in a square.</summary>
    private sealed class Rough(Vector2 low, Vector2 high) : IStepCosts
    {
        public float Extra(Vector3 from, Vector3 to)
        {
            var n = 0;
            for (var k = 0; k < 40; k++)
            {
                var p = Vector3.Lerp(from, to, (k + 0.5f) / 40);
                if (p.X > low.X && p.X < high.X && p.Z > low.Y && p.Z < high.Y) n++;
            }
            return 3 * Vector3.Distance(from, to) * n / 40;
        }
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3)]
    public void WithShippedCostsItIsNeverDearerThanDetours(int seed)
    {
        using var map = NavPolyanyaTests.Map(NavPolyanyaTests.Scattered(seed, 58, 60), NavPolyanyaTests.Small);
        var rules = new NavRules { StepCosts = new Rough(new(18, 14), new(38, 44)) };

        Assert.True(Compare(map, (_, _) => rules, seed).Ways > 40);
    }

    [Fact]
    public void DetourIsAskedOverAllTheGround()
    {
        // Detour goes by the middles of edges: held to the ground a cheaper way can run over it takes another way here, six yalms dearer.
        using var map = NavPolyanyaTests.Map(NavPolyanyaTests.Scattered(82, 58, 60), NavPolyanyaTests.Small);
        var rules = new NavRules { StepCosts = new Rough(new(18, 14), new(38, 44)) };
        var prices = new Prices(map, rules);
        Vector3 from = new(30.766144f, 0.1f, 7.5315695f), to = new(36.783485f, 0.1f, 45.07849f);

        map.WaySearch = WaySearch.Detour;
        var before = map.FindPath(from, to, 0.5f, 2f, rules);
        map.WaySearch = WaySearch.Polyanya;
        var now = map.FindPath(from, to, 0.5f, 2f, rules);

        Assert.InRange(prices.Of(now), 38, prices.Of(before) + 0.02);
    }

    // The last two: a way right along an edge of the ground the line lies on is off it, on whichever side the corridor goes.
    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(112), InlineData(218)]
    public void WithALineToKeepAwayFromItIsNeverDearerThanDetours(int seed)
    {
        using var map = NavPolyanyaTests.Map(NavPolyanyaTests.Scattered(seed, 58, 60), NavPolyanyaTests.Small);

        Compare(map, (from, to) => map.FindPath(from, to, 0.5f, 2f) is { IsComplete: true } first ? new NavRules { Avoid = new AvoidLine(first.Corners) } : null, seed);
    }

    /// <summary>
    /// Ways right along edges of the ground the line lies on: along a tile's border where the polygon beyond is a neighbour of the edge for
    /// part of it only, and past several polygons on both sides, where Detour names the far end before the crossings on the way there.
    /// </summary>
    [Theory]
    [InlineData(new[] { 32, 27.4f, 0.7f, 32.6f }, new[] { 0, 21, 8, 24, 0, 24, 8, 32, 8, 21, 20, 24, 8, 24, 20, 32, 20, 21, 29, 24, 20, 24, 29, 32, 29, 21, 32, 24, 29, 24, 32, 32, 0, 32, 1, 44, 6, 32, 10, 44, 10, 32, 32, 44 })]
    [InlineData(new[] { 4.4f, 63.6f, 31.4f, 6.7f }, new[] { 7, 5, 14, 14, 7, 14, 14, 24, 7, 24, 14, 32, 14, 5, 31, 14, 14, 24, 31, 32, 31, 5, 32, 14, 4, 59, 6, 64, 6, 32, 32, 43, 6, 43, 32, 46, 6, 46, 32, 59, 6, 59, 32, 64 })]
    public void AlongTheEdgeOfTheLinesGroundItIsNeverDearerThanDetours(float[] ends, int[] rectangles)
    {
        using var map = HandLaid.Map(rectangles.Chunk(4).Select(r => new (float, float)[] { (r[0], r[1]), (r[2], r[1]), (r[2], r[3]), (r[0], r[3]) }).ToArray());
        Vector3 from = new(ends[0], 0, ends[1]), to = new(ends[2], 0, ends[3]);
        map.WaySearch = WaySearch.Detour;
        var rules = new NavRules { Avoid = new AvoidLine(map.FindPath(from, to, 0.1f, 1f).Corners) };
        var prices = new Prices(map, rules);
        var before = map.FindPath(from, to, 0.1f, 1f, rules);
        map.WaySearch = WaySearch.Polyanya;
        var now = map.FindPath(from, to, 0.1f, 1f, rules);

        Assert.InRange(prices.Of(now), 40, prices.Of(before) + 0.02);
    }

    /// <summary>Hills of up to 10 yalms, some of them too steep to walk, with a few boxes.</summary>
    private static ZoneScene Hills(int seed)
    {
        var random = new Random(seed);
        const int across = 30;
        var tops = Enumerable.Range(0, 9).Select(_ => (At: new Vector2(random.NextSingle(), random.NextSingle()) * 2 * across, High: 3 + 7 * random.NextSingle(), Wide: 5 + 6 * random.NextSingle())).ToArray();
        var points = new List<Vector3>();
        var triangles = new List<int>();
        for (var z = 0; z <= across; z++)
            for (var x = 0; x <= across; x++)
            {
                Vector2 at = new(2 * x, 2 * z);
                points.Add(new(at.X, tops.Sum(t => t.High * MathF.Exp(-Vector2.DistanceSquared(at, t.At) / (t.Wide * t.Wide))), at.Y));
                if (x == across || z == across) continue;
                var i = z * (across + 1) + x;
                triangles.AddRange([i, i + across + 1, i + 1, i + 1, i + across + 1, i + across + 2]);
            }
        var builder = new ZoneScene.Builder();
        builder.Place(builder.Mesh(points.ToArray(), triangles.ToArray()), Matrix4x4.Identity);
        for (var i = 0; i < 12; i++)
        {
            Vector3 low = new(2 + 50 * random.NextSingle(), -1, 2 + 50 * random.NextSingle());
            builder.Block(low, low + new Vector3(1 + 3 * random.NextSingle(), 16, 1 + 3 * random.NextSingle()));
        }
        return builder.Build();
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4)]
    public void OverHillsItIsNeverDearerThanDetours(int seed)
    {
        using var map = NavPolyanyaTests.Map(Hills(seed), NavPolyanyaTests.Small);

        Assert.True(Compare(map, (_, _) => null, seed).Ways > 10);
    }
}
