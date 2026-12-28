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
