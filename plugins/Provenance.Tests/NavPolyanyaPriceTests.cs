using System;
using System.Collections.Generic;
using System.Globalization;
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
/// its way is never dearer than Detour's, and where there is a cheaper one it often finds it.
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
            var over = new int[samples.Length];
            foreach (var tile in map.Tiles())
                map.Tile(tile)!.Polygons((corners, flags) =>
                {
                    var ring = corners.ToArray().Select(c => new Vector2(c.X, c.Z)).ToArray();
                    if (corners[0].Y > -1)
                        for (var i = 0; i < samples.Length; i++)
                            if (Within(samples[i], ring, 0.01f)) over[i]++;
                    if ((flags & GroundFlags.Swim) == 0 && corners[0].Y > -1) dry.Add(ring); // The pools' beds lie at -4.
                    if (corners[0].Y > -1 && samples.Any(p => Length(p, p + new Vector2(0.02f, 0), ring) > 0)) avoided.Add(ring);
                });
            Unclear = over.Any(n => n > 1);
        }

        /// <summary>The line to keep away from runs along an edge of two polygons somewhere: which of them the map counts as its ground can't be told from here.</summary>
        public bool Unclear { get; }

        private static bool Within(Vector2 p, Vector2[] ring, float slack)
        {
            var (least, most) = (float.PositiveInfinity, float.NegativeInfinity);
            for (var i = 0; i < ring.Length; i++)
            {
                var (a, along) = (ring[i], ring[(i + 1) % ring.Length] - ring[i]);
                var off = ((p.X - a.X) * along.Y - (p.Y - a.Y) * along.X) / along.Length();
                (least, most) = (Math.Min(least, off), Math.Max(most, off));
            }
            return least > -slack || most < slack;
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
            const float swim = 0.5f;
            Assert.Equal(1 + swim, NavPolyanyaTests.Small.SwimCost);
            if (rules?.Avoid is not { } line) return path.RoutingCost + swim * Swum(path);
            double price = path.RoutingCost;
            for (var i = 1; i < path.Corners.Count; i++) price += line.Extra(path.Corners[i - 1], path.Corners[i]);
            return price + Steps(path).SelectMany(Pieces).Sum(s => Math.Min(Side(s.A + s.Aside, s.B + s.Aside), Side(s.A - s.Aside, s.B - s.Aside)));

            // Swum and on the line's ground, each as the polygons on that side say: along an edge between two the way can go by either.
            double Side(Vector2 a, Vector2 b) => swim * (Vector2.Distance(a, b) - dry.Sum(ring => Length(a, b, ring))) + AvoidLine.Factor * avoided.Sum(ring => Length(a, b, ring));
        }

        /// <summary>A step in pieces of a quarter of a yalm at most: which side is the cheaper can change on the way.</summary>
        private static IEnumerable<(Vector2 A, Vector2 B, Vector2 Aside)> Pieces((Vector2 A, Vector2 B, Vector2 Aside) step)
        {
            var many = (int)MathF.Ceiling(4 * Vector2.Distance(step.A, step.B));
            for (var i = 0; i < many; i++) yield return (Vector2.Lerp(step.A, step.B, (float)i / many), Vector2.Lerp(step.A, step.B, (i + 1f) / many), step.Aside);
        }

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
    private (int Ways, int Cheaper, int Detours) Compare(GroundMap map, Func<Vector3, Vector3, NavRules?> rulesFor, int seed, int pairs = 60, Func<GroundPath, bool>? counts = null, double within = 0.02)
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
            if (before.CrossesRepeatedSpot == now.CrossesRepeatedSpot) Assert.True(price <= old + within, $"seed {seed}: {from} to {to}: {price:0.000} where Detour's costs {old:0.000}");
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

    /// <summary>
    /// Along a shore one walks, whichever polygons the corridor goes through: past several of them along a tile's border, between which Detour names no crossing, and a hair
    /// beside the shore, where Detour's rounding put the corner before.
    /// </summary>
    [Theory]
    [InlineData(new[] { 64, 0, 25.453812f, 41.13453f },
        new[] { "59.2 26 64 25.6 64 32", "59.2 26 64 32 57.6 32", "32 32 42.8 32 42 47 32 47.2", "32 47.2 42 47 42.2 49 32 49.4", "32 49.4 42.2 49 42 50.6 32 50.4", "42.2 49 44.4 49.2 44.4 50.6 42 50.6",
            "44.4 49.2 56 49.2 56 50.6", "44.4 49.2 56 50.6 44.4 50.6", "56 49.2 62.6 49.2 62.6 50.8 56 50.6", "62.4 32 64 32 64 47.4 62.4 47.2", "62.4 47.2 64 47.4 64 49.2", "62.4 47.2 64 49.2 62.6 49.2", "64 0 73.4 28.4 64 29.2" },
        new[] { "19.4 41 28.4 41.2 26.8 51.6 20 50.4", "28.4 41.2 32 43 32 52.8 26.8 51.6", "59.2 0 64 0 64 5.8 57.6 6.6", "57.6 6.6 64 5.8 64 25.6 59.2 26", "57.4 47.4 62.4 47.2 62.6 49.2 56 49.2" })]
    [InlineData(new[] { 24.491072f, 31.464636f, 95.04833f, 30.446373f },
        new[] { "21.8 30.8 30 30.6 30.4 32", "21.8 30.8 30.4 32 20 32", "30 30.6 32 32 30.4 32", "39.8 32 42.6 32 43 34.4 39.6 33.8", "43 34.4 48.6 34.4 47.6 39.6 43.2 38.4", "48.6 34.4 64 34.2 64 39 47.6 39.6",
            "64 21.8 88.4 21 89.6 32 64 32", "64 32 66.6 32 67 49.8 64 50.6" },
        new[] { "27 32 32 32 32 38.2 27.6 40.2", "32 32 39.8 32 39.6 33.8 32 34.4", "39.6 33.8 43 34.4 43.2 38.4 40.2 39.2", "88.4 21 96 23.4 96 32 89.6 32", "84.2 32 93.4 32 93 49.8 83.8 51.2" })]
    [InlineData(new[] { 31.600403f, 15.929449f, 75.592896f, 36.16991f },
        new[] { "30 5.2 32 3.6 32 32", "32 19.4 57.8 19.4 54.6 21.6", "32 19.4 54.6 21.6 32 21.4", "55.4 0 64 0 64 19.4 57.8 19.4", "64 11.8 83.8 24.8 64 25.6", "64 25.6 83.8 24.8 85.8 32 64 32",
            "74.6 32 89.8 32 89.6 35.2 73.8 35.2", "73.8 35.2 89.6 35.2 90 37", "73.8 35.2 90 37 74.4 36.6" },
        new[] { "57.8 19.4 64 19.4 64 21.6 54.6 21.6" })]
    [InlineData(new[] { 30.098785f, 35.345097f, 85.22004f, 24.104305f },
        new[] { "31 32 32 32 32 37.4 30.6 37.4", "38.6 11 64 10.4 64 32 41.4 32", "62.4 32 64 32 64 42.8", "84.4 15.4 85.8 18.2 85.8 30 84.8 29.8", "84.8 29.8 85.8 30 86 32 84.6 32", "64 32 78.6 32 78.2 39 64 37.6" },
        new[] { "29.8 32 31 32 30.6 37.4 29.4 37.4", "32 14.8 38.6 11 41.4 32 32 32", "32 32 35.8 32 35.6 41.6 32 40.2", "35.8 32 55.2 32 54.4 41.6 35.6 41.6", "64 30 84.8 29.8 84.6 32 64 32" })]
    // Beside its corridor of dry polygons, over a polygon folded over the water, and where the line runs a little beside all the polygons there are.
    [InlineData(new[] { 76.705795f, 17.2f, 61.497364f, 16.869993f },
        new[] { "48.6 16.2 64 17 64 19.6 46.6 19.6", "64 6.6 66.8 6.6 66.8 18.2 64 16.2", "64 16.2 66.8 18.2 66.2 23.2 64 21.8", "66.8 6.6 76.8 7 76.6 17.2 66.8 18.2", "66.8 18.2 76.6 17.2 76.8 24 66.2 23.2" },
        new[] { "46.8 2.8 64 3.2 64 17 48.6 16.2" })]
    [InlineData(new[] { 18.470533f, 40.745068f, 51.18491f, 33.11946f },
        new[] { "13 32 32 32 32 41 15.2 41.6", "61.8 35.2 61.4 32 46.8 33.6" },
        new[] { "32 32 61.4 32 61.8 35.2 32 35.4", "32 35.4 61.8 35.2 62 36.2 32 36.4" })]
    [InlineData(new[] { 33.186245f, 10.168104f, 11.958509f, 5.6661863f },
        new[] { "0 0 14.8 0 15.6 5.2 0 5", "0 5 15.6 5.2 17.8 6.8", "14.8 0 32 0 32 5.2 15.6 5.2", "32 0 33.8 0 34 23.4", "32 0 34 23.4 32 22.2" },
        new[] { "15.6 5.2 32 5.2 32 6.6", "15.6 5.2 32 6.6 17.8 6.8" })]
    [InlineData(new[] { 91.812965f, 46.2f, 37.87264f, 0.92931205f },
        new[] { "28.2 0 32 0 32 24.6 27.2 24.6", "27.2 24.6 32 24.6 32 28 27 28.2", "32 0 34.8 0 34.4 5.8 32 4.4", "34.8 0 40.6 0 40.6 5.4 34.4 5.8", "52.8 4.8 64 4.6 64 32 52.2 32", "32 32 57.6 32 57.4 50 32 50.8", "58.4 32 64 32 64 51 58.4 50.4", "64 45.2 77.8 45.2 79.2 46.2 64 46.4", "77.8 45.2 83.8 45.4 84.8 46.2 79.2 46.2", "83.8 45.4 96 45.6 96 46.2 84.8 46.2" },
        new[] { "32 4.4 34.4 5.8 34.6 32 32 32" })]
    [InlineData(new[] { 14.099515f, 53.63995f, 38.31787f, 62.873966f },
        new[] { "13.6 44.4 14.8 44.4 14.6 62.8 13.2 63", "32 61.2 44.2 61.6 44 64 32 64" },
        new[] { "14.8 44.4 32 44.2 32 63.2 14.6 62.8", "32 51.8 44.6 51.8 44.2 61.6 32 61.2" })]
    [InlineData(new[] { 64f, 15.432496f, 77.8959f, 23.89137f },
        new[] { "54.2 0 64 0 64 21.6 54.6 22.2", "64 17.2 67.2 18.8 68 27.2 64 28", "67.6 6.2 96 16.8 67.2 18.8", "67.2 18.8 96 16.8 96 27", "67.2 18.8 96 27 68 27.2" },
        new[] { "64 6.2 67.6 6.2 67.2 18.8 64 17.2" })]
    [InlineData(new[] { 6.0229807f, 63.81341f, 68.97601f, 61.41996f },
        new[] { "19.4 14.4 21.8 32 19.4 32", "21.2 14.6 32 14.4 32 32 21.8 32", "0 32 10 32 10 60.8 0 61", "0 61 10 60.8 10.6 62.2 0 62.2",
            "10 32 21.2 32 21.6 61.2 10 60.8", "54.2 59.2 55 59.6 55.2 64 54.2 64", "55 59.6 64 59 64 64 55.2 64", "64 59.4 70.8 59.4 71 64",
            "64 59.4 71 64 64 64" },
        new[] { "0 62.2 10.6 62.2 11.2 62.4", "0 62.2 11.2 62.4 0 62.4", "0 62.4 11.2 62.4 11.4 64", "0 62.4 11.4 64 0 64", "21.2 32 27.2 32 26.6 61.2 21.6 61.2",
            "29.2 32 32 32 32 61", "32 59 54.2 59.2 54.2 64 32 64" })]
    public void AlongAShoreItIsNeverDearerThanDetours(float[] ends, string[] dry, string[] water)
    {
        using var map = HandLaid.Map(Rings(dry), Rings(water));
        var prices = new Prices(map, null);
        Vector3 one = new(ends[0], 0, ends[1]), other = new(ends[2], 0, ends[3]);

        foreach (var (from, to) in new[] { (one, other), (other, one) })
        {
            map.WaySearch = WaySearch.Detour;
            var before = map.FindPath(from, to, 0.3f, 1);
            map.WaySearch = WaySearch.Polyanya;
            var now = map.FindPath(from, to, 0.3f, 1);

            Assert.True(now.IsComplete);
            Assert.True(prices.Of(now) <= prices.Of(before) + 0.02, $"{from} to {to}: {prices.Of(now):0.000} where Detour's costs {prices.Of(before):0.000}");
        }
    }

    private static (float, float)[][] Rings(string[] polygons) => polygons.Select(p => p.Split(' ').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).Chunk(2).Select(c => (c[0], c[1])).ToArray()).ToArray();

    /// <summary>Where a way touches water and the corridor pulled tight strays from the search's line, the pulled one stays: its price is counted from its own corners.</summary>
    [Fact]
    public void PastWaterTheCorridorPulledTightStaysTheWay()
    {
        using var map = HandLaid.Map(Rings(["55.2 18 64 17.6 64 32", "64 23.6 88.2 23.8 64 23.8", "64 23.8 88.2 23.8 88.2 32 64 32", "87.8 32 94.2 32 94 33.4"]), Rings(["89 23.8 96 32 89.2 32"]));

        var path = map.FindPath(new(64, 0, 18.920174f), new(92.62973f, 0, 32), 0.3f, 1);

        Assert.NotNull(path.SearchCost);
        Assert.InRange(new Prices(map, null).Of(path), 37, 37.88);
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
            gone++;
            return StuckIn(first);
        }, seed);
        Assert.True(gone > 40);
    }

    /// <summary>Stuck three times in the middle of a way's first stretch, going its way.</summary>
    private static NavRules StuckIn(GroundPath way)
    {
        var store = new LearnedStuck();
        var (a, b) = (way.Corners[0], way.Corners[1]);
        for (var n = 1; n <= 3; n++) store.Fail(132, Vector3.Lerp(a, b, 0.5f), MathF.Atan2(b.X - a.X, b.Z - a.Z), StuckCause.BlockedWhereOpen, n);
        return new NavRules { Learned = new StuckRouteCosts(store.For(132, 4), 4) };
    }

    [Fact]
    public void RoundASpotOneGotStuckAtOverAndOverItTakesDetoursWayWhereThatIsShorter()
    {
        // Here Detour comes round the spot in 13 yalms; the ways the any-angle search knows round it take 17.
        using var map = NavPolyanyaTests.Map(NavPolyanyaTests.Scattered(60, 58, 60), NavPolyanyaTests.Small);
        Vector3 from = new(12.154333f, 0.1f, 35.321774f), to = new(18.257404f, 0.1f, 43.5561f);
        var rules = StuckIn(map.FindPath(from, to, 0.5f, 2f));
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
    /// Where Detour's way is by far not the cheapest. Each of these is only found by one of the steps that look for a cheaper one: a bend round a spot
    /// one got stuck at put on the shortest way as well, a third try to keep off rough ground, and a straighter way beside Detour's that may go over the
    /// line's own ground where that one does.
    /// </summary>
    [Theory]
    [InlineData("stuck", 1, new[] { 39.79551f, 25.196882f, 23.685629f, 35.118008f }, 15, false)]
    [InlineData("rough", 7, new[] { 47.896786f, 34.767185f, 9.421386f, 32.789738f }, 15, true)]
    [InlineData("line", 1, new[] { 44.79838f, 51.861343f, 27.05427f, 23.483671f }, 1, true)]
    public void ACheaperWayThanDetoursIsFound(string what, int seed, float[] ends, float saves, bool searched)
    {
        using var map = NavPolyanyaTests.Map(NavPolyanyaTests.Scattered(seed, 58, 60), NavPolyanyaTests.Small);
        Vector3 from = new(ends[0], 0.1f, ends[1]), to = new(ends[2], 0.1f, ends[3]);
        var first = map.FindPath(from, to, 0.5f, 2f);
        var rules = what switch
        {
            "stuck" => StuckIn(first),
            "rough" => new NavRules { StepCosts = new Rough(new(18, 14), new(38, 44)) },
            _ => new NavRules { Avoid = new AvoidLine(first.Corners) },
        };
        var prices = new Prices(map, rules);
        map.WaySearch = WaySearch.Detour;
        var before = map.FindPath(from, to, 0.5f, 2f, rules);
        map.WaySearch = WaySearch.Polyanya;

        var now = map.FindPath(from, to, 0.5f, 2f, rules);

        Assert.False(now.CrossesRepeatedSpot);
        Assert.Equal(searched, now.SearchCost != null);
        Assert.InRange(prices.Of(now), Vector3.Distance(from, to), prices.Of(before) - saves);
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

    /// <summary>Where the line's ground has a shore, a way along that is on it by the one side and swims by the other: it costs the cheaper of the two. The first four go red where it costs nothing, the last two where it costs the dearer.</summary>
    [Theory]
    [InlineData(47), InlineData(191), InlineData(268), InlineData(292), InlineData(136), InlineData(190)]
    public void WithWaterAndALineToKeepAwayFromItIsNeverDearerThanDetours(int seed)
    {
        using var map = NavPolyanyaTests.Map(Pools(seed), NavPolyanyaTests.Small);
        var lines = 0;

        Compare(map, (from, to) =>
        {
            if (map.FindPath(from, to, 0.5f, 2f) is not { IsComplete: true } first) return null;
            var rules = new NavRules { Avoid = new AvoidLine(first.Corners) };
            if (new Prices(map, rules).Unclear) return null;
            lines++;
            return rules;
        }, seed, within: 0.15);
        Assert.True(lines > 20, $"{lines}");
    }

    /// <summary>
    /// A second way of 28 yalms, 24 of them right along the shore of the ground the first one goes over: by the dry side it is on that ground, by the wet side it swims, so those cost
    /// 12 more. Round by the far bank it is 2 x 4.5 + 24 yalms, all of them dry and off that ground.
    /// </summary>
    [Fact]
    public void AlongTheShoreOfTheLinesGroundASecondWayIsStillOnThatGround()
    {
        using var map = HandLaid.Map(
            [[(4, 0), (28, 0), (28, 16), (28, 20), (4, 20), (4, 16)], [(4, 24), (28, 24), (28, 28), (4, 28)],
                [(0, 16), (4, 16), (4, 20), (4, 24), (4, 28), (0, 28)], [(28, 16), (32, 16), (32, 28), (28, 28), (28, 24), (28, 20)]],
            [[(4, 20), (28, 20), (28, 24), (4, 24)]]);
        var rules = new NavRules { Avoid = new AvoidLine([new(5, 0, 8), new(27, 0, 8)]) };

        var way = map.FindPath(new(2, 0, 20), new(30, 0, 20), 0.1f, 1f, rules);

        Assert.True(way.IsComplete);
        Assert.InRange(way.Length, 32.9f, 33);
    }

    /// <summary>A flight up to a landing, so long seen from above, one beside it that goes on up and back, and a lift from the foot to the top.</summary>
    private static GroundMap TwoFlights(float run, float high, Vector3 liftFrom, Vector3 liftTo)
    {
        var builder = new ZoneScene.Builder().Floor(-6, 0, 0, 4, 0).Floor(run, 0, run + 3, 9, high / 2).Floor(-6, 5, 0, 9, high);
        void Flight(float low, float top, float z) => builder.Place(builder.Mesh([new(0, low, z), new(run, top, z), new(run, top, z + 4), new(0, low, z + 4)], [0, 2, 1, 0, 3, 2]), Matrix4x4.Identity);
        Flight(0, high / 2, 0);
        Flight(high, high / 2, 5);
        return NavPolyanyaTests.Map(builder.Build(), NavPolyanyaTests.Small, new GroundLink(liftFrom, liftTo, LinkKind.Lift, true, 1));
    }

    /// <summary>
    /// Up 40 yalms by two flights side by side, or by the lift from the foot to the top: seen from above the walk is the shorter, but the lift's price
    /// has its climb in it and the walk's hasn't.
    /// </summary>
    [Theory]
    [InlineData(30), InlineData(40)]
    public void ALiftThatSavesTheClimbIsTakenWhereDetourTakesIt(float high)
    {
        using var map = TwoFlights(35, high, new(-3, 0, 2), new(-3, high, 7));

        var path = map.FindPath(new(-1, 0, 2), new(-1, high, 7));

        Assert.Equal(LinkKind.Lift, Assert.Single(path.Links).Kind);
        Assert.InRange(path.RoutingCost, 72, 76.02f);
    }

    /// <summary>
    /// The same up a gentle and even slope: the walk, 75.83 from above, costs as good as nothing over what that length and the climb make together (76.00), and the lift, which costs 75.90, lies
    /// between. So the climb may not be counted in the least a way can cost.
    /// </summary>
    [Fact]
    public void ALiftAHairCheaperThanAnEvenSlopeIsTaken()
    {
        const float high = 5;
        using var map = TwoFlights(35.6f, high, new(-3, 0, 3.4f), new(-3, high, 5.6f));

        var path = map.FindPath(new(-1.05f, 0, 3.4f), new(-1.05f, high, 5.6f));

        Assert.Equal(LinkKind.Lift, Assert.Single(path.Links).Kind);
        Assert.InRange(path.RoutingCost, 75, 75.91f);
    }

    /// <summary>
    /// From the foot of an upright wall: put on the ground one can stand high up on it, though the way starts at its foot. No way is that long, so it says nothing of
    /// what the way found may cost: round the box the shorter way goes over a hump, and the longer level one costs less.
    /// </summary>
    [Fact]
    public void FromTheFootOfAWallTheWayIsNoDearerThanDetours()
    {
        const float wall = 1.99f; // The same cell as 2: upright.
        using var map = HandLaid.Map((x, z) => x == wall ? 5 : x is 6 or 7 && z == 11.6f ? 1.4f : 0,
            [(2, 8), (2, 11.6f), (wall, 10.2f)],
            [(2, 4), (6, 4), (6, 8), (2, 8)], [(2, 8), (6, 8), (6, 11.6f), (2, 11.6f)], [(2, 11.6f), (6, 11.6f), (6, 16), (2, 16)],
            [(6, 4), (7, 4), (7, 8), (6, 8)], [(6, 11.6f), (7, 11.6f), (7, 16), (6, 16)],
            [(7, 4), (12, 4), (12, 8), (7, 8)], [(7, 8), (12, 8), (12, 11.6f), (7, 11.6f)], [(7, 11.6f), (12, 11.6f), (12, 16), (7, 16)]);
        Vector3 from = new(1.8f, 5, 10), to = new(12, 0, 10);
        map.WaySearch = WaySearch.Detour;
        var before = map.FindPath(from, to, 1, 5);
        map.WaySearch = WaySearch.Polyanya;
        var now = map.FindPath(from, to, 1, 5);

        Assert.True(now.IsComplete);
        Assert.True(now.RoutingCost <= before.RoutingCost + 0.02, $"{now.RoutingCost:0.000} where Detour's costs {before.RoutingCost:0.000}");
    }

    /// <summary>
    /// From a point on a tile's border where a slope beyond it lies over the level start: the straight way begins on the slope, 2.3 higher, and is as long as the straight line
    /// from up there. The line from where one stands is shorter, and so is the way along the level ground first.
    /// </summary>
    [Fact]
    public void FromUnderASlopeAtABorderTheWayIsNoDearerThanDetours()
    {
        float Slope(float x) => 20.2f - 0.8f * x;
        using var map = HandLaid.Map((polygon, x, _) => polygon is 3 or 4 ? Slope(x) : 10,
            [(10, 32), (9, 30.6f), (11, 30.6f)], [(10, 32), (11, 30.6f), (12, 32)], [(11, 30.6f), (12.4f, 32), (12, 32)],
            [(5.6f, 32), (16.6f, 32), (16.6f, 32.4f)], [(5.6f, 32), (10, 26.6f), (16.6f, 31), (16.6f, 32)], [(12, 32), (12.4f, 32), (12.4f, 34), (12, 34)]);
        Vector3 from = new(10, 10, 32), to = new(13.2f, Slope(13.2f), 31.6f);
        map.WaySearch = WaySearch.Detour;
        var before = map.FindPath(from, to, 0.6f, 1.5f);
        map.WaySearch = WaySearch.Polyanya;
        var now = map.FindPath(from, to, 0.6f, 1.5f);

        Assert.True(now.IsComplete);
        Assert.True(now.RoutingCost <= before.RoutingCost + 0.02, $"{now.RoutingCost:0.000} where Detour's costs {before.RoutingCost:0.000}");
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

    // Over the last three the shortest way seen from above is up to 0.6 yalms dearer than Detour's.
    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(6), InlineData(10), InlineData(69)]
    public void OverHillsItIsNeverDearerThanDetours(int seed)
    {
        using var map = NavPolyanyaTests.Map(Hills(seed), NavPolyanyaTests.Small);

        Assert.True(Compare(map, (_, _) => null, seed).Ways > 10);
    }
}
