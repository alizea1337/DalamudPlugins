using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Ground.Search;
using Xunit;

namespace Provenance.Tests;

/// <summary>What the any-angle search offers beyond the ground map's question from one point to one: how it ended, several goals, its kept views.</summary>
public class NavAnyAngleSearchTests
{
    /// <summary>A mesh of its own with the search over it, as the ground map has it.</summary>
    private sealed class Bench
    {
        private readonly DtNavMesh mesh = new();
        private readonly DtNavMeshQuery query;
        private readonly HashSet<TileCoord> there = new();
        private readonly NavFilter filter;
        public readonly TileViews Views;
        public readonly AnyAngleSearch Search;

        public Bench(ZoneScene scene, GroundSettings settings, Func<TileCoord, bool>? which = null, params GroundLink[] links)
        {
            mesh.Init(new DtNavMeshParams { orig = RcVec3f.Zero, tileWidth = settings.TileSize, tileHeight = settings.TileSize, maxTiles = 1 << 14, maxPolys = 1 << DtDetour.DT_POLY_BITS },
                settings.VertsPerPoly);
            var builder = new GroundTileBuilder(settings);
            foreach (var coord in GroundTileBuilder.TilesToBuild(scene, settings))
                if (which?.Invoke(coord) != false && builder.Build(scene, coord, links).Data is { } data)
                {
                    GroundTile.MakeRoomForLinks(data);
                    mesh.AddTile(data, 0, 0, out _);
                    there.Add(coord);
                }
            query = new DtNavMeshQuery(mesh);
            filter = new NavFilter(settings);
            Views = new TileViews(mesh);
            Search = new AnyAngleSearch(mesh, Views, there.Contains);
        }

        public Islands Islands() => new(mesh);

        public Goal On(Vector3 at)
        {
            query.FindNearestPoly(new RcVec3f(at.X, at.Y, at.Z), new RcVec3f(0.5f, 1, 0.5f), new NavFilter(NavPolyanyaTests.Small, walkOnly: true), out var reference, out _, out _);
            Assert.NotEqual(0, reference);
            return new Goal(reference, at);
        }

        public Goal? TryOn(Vector3 at)
        {
            query.FindNearestPoly(new RcVec3f(at.X, at.Y, at.Z), new RcVec3f(0.01f, 1, 0.01f), new NavFilter(NavPolyanyaTests.Small, walkOnly: true), out var reference, out _, out var over);
            return reference != 0 && over ? new Goal(reference, at) : null;
        }

        public SearchEnd Ask(Vector3 from, Vector3[] to, int limit = AnyAngleSearch.MostNodes, CancellationToken stop = default)
            => Search.Find(On(from).Polygon, from, to.Select(On).ToArray(), filter, limit: limit, stop: stop);
    }

    [Fact]
    public void WhatIsJoinedToWhatIsKnownWithoutASearch()
    {
        // Three floors in a row, a yalm apart: a drop from the first to the second, a door between the second and the third, and a fourth alone.
        var scene = new ZoneScene.Builder().Floor(0, 0, 20, 20, 0).Floor(24, 0, 44, 20, 0).Floor(48, 0, 68, 20, 0).Floor(0, 24, 20, 44, 0).Build();
        var bench = new Bench(scene, NavPolyanyaTests.Small, null,
            new GroundLink(new(19, 0, 10), new(25, 0, 10), LinkKind.Drop, false, 1), new GroundLink(new(43, 0, 10), new(49, 0, 10), LinkKind.Door, true, 2));
        Vector3 one = new(3, 0, 3), alsoOne = new(18, 0, 18), two = new(34, 0, 3), three = new(66, 0, 18), alone = new(3, 0, 40);
        var islands = bench.Islands();
        bool Joined(Vector3 from, Vector3 to, NavRules? rules = null) => islands.Joined(bench.On(from).Polygon, bench.On(to).Polygon, new NavFilter(NavPolyanyaTests.Small, rules: rules));

        Assert.True(Joined(one, alsoOne) && Joined(one, two) && Joined(two, three) && Joined(three, two) && Joined(one, three));
        Assert.False(Joined(two, one) || Joined(three, one) || Joined(one, alone) || Joined(alone, one));
        Assert.False(Joined(one, two, new NavRules { BadLinks = System.Collections.Immutable.ImmutableHashSet.Create(1u) }));
        Assert.False(Joined(one, two, new NavRules { Links = GroundLinkUse.WalkOver }));
    }

    [Fact]
    public void ItTellsNoWayFromTilesMissingAndFromGivingUp()
    {
        var scene = new ZoneScene.Builder().Floor(0, 0, 30, 14, 0).Floor(0, 34, 30, 46, 0).Build();
        var whole = new Bench(scene, NavPolyanyaTests.Small);
        var partly = new Bench(scene, NavPolyanyaTests.Small, tile => tile != new TileCoord(1, 0));
        Vector3 from = new(3, 0, 5), to = new(26, 0, 9), away = new(3, 0, 40);

        Assert.Equal(SearchEnd.Found, whole.Ask(from, [to]));
        Assert.Equal(SearchEnd.NoWay, whole.Ask(from, [away]));
        Assert.Equal(SearchEnd.NeedsTiles, partly.Ask(from, [away]));
        Assert.Equal(SearchEnd.GaveUp, whole.Ask(from, [away], limit: 0));
        Assert.Equal(SearchEnd.GaveUp, whole.Ask(from, [away], stop: new CancellationToken(true)));
        // And it is as good as new for the next question.
        Assert.Equal(SearchEnd.Found, whole.Ask(from, [to]));
    }

    [Fact]
    public void ToldToStopWhilstItSearchesItGivesUp()
    {
        var bench = new Bench(NavPolyanyaTests.Scattered(7, 140, 300, deck: 8), NavPolyanyaTests.Small);
        Vector3 from = new(1, 0, 1);
        var (start, goals, filter) = (bench.On(from), new[] { bench.On(new(70, 8, 70)) }, new NavFilter(NavPolyanyaTests.Small));
        Assert.Equal(SearchEnd.NoWay, bench.Search.Find(start.Polygon, from, goals, filter));
        var all = bench.Search.Nodes;
        using var stop = new CancellationTokenSource();

        // Asked once a hundred nodes are made whether there can be a way at all: that is when it is told.
        var end = bench.Search.Find(start.Polygon, from, goals, filter, stop: stop.Token, patience: 100, inVain: () => { stop.Cancel(); return false; });

        Assert.Equal(SearchEnd.GaveUp, end);
        Assert.InRange(bench.Search.Nodes, 100, all / 4);
    }

    [Fact]
    public void ToldTheOnlyGroundThereIsItLeavesItForNoShorterWay()
    {
        // A block to go round: on one side it is short, on the other long.
        var bench = new Bench(new ZoneScene.Builder().Floor(0, 0, 45, 30, 0).Block(new(20, 0, 6), new(24, 3, 26)).Build(), NavPolyanyaTests.Small);
        Vector3 from = new(3, 0, 8), to = new(42, 0, 8);
        var (start, goals, filter, path) = (bench.On(from), new[] { bench.On(to) }, new NavFilter(NavPolyanyaTests.Small), new long[256]);
        HashSet<long> Way() => path.Take(bench.Search.Corridor(path)).ToHashSet();
        Assert.Equal(SearchEnd.Found, bench.Search.Find(start.Polygon, from, goals, filter));
        var (least, near) = (bench.Search.Cost, Way());
        var past = new HashSet<long> { bench.On(new(22, 0, 3)).Polygon };
        Assert.True(near.Overlaps(past));
        Assert.Equal(SearchEnd.Found, bench.Search.Find(start.Polygon, from, goals, filter, shut: past));
        var far = Way();
        Assert.False(far.Overlaps(past));

        Assert.Equal(SearchEnd.Found, bench.Search.Find(start.Polygon, from, goals, filter, only: far));

        Assert.True(Way().IsSubsetOf(far) && bench.Search.Cost > least + 5, $"{bench.Search.Cost} against {least}");
        far.ExceptWith([bench.On(new(22, 0, 28)).Polygon]);
        Assert.Equal(SearchEnd.NoWay, bench.Search.Find(start.Polygon, from, goals, filter, only: far));
    }

    [Fact]
    public void OfSeveralGoalsTheNearestIsReachedAlsoWhereTwoLieOnOnePolygon()
    {
        var bench = new Bench(new ZoneScene.Builder().Floor(0, 0, 45, 14, 0).Build(), NavPolyanyaTests.Small);
        Vector3 from = new(3, 0, 5);

        foreach (var (goals, nearest) in new (Vector3[] Goals, int Nearest)[]
        {
            ([new(12, 0, 5), new(8, 0, 5)], 1),
            ([new(44, 0, 5), new(36, 0, 12), new(36, 0, 5)], 2),
            ([new(40, 0, 5), new(20, 0, 5), new(5, 0, 5)], 2),
        })
        {
            Assert.Equal(SearchEnd.Found, bench.Ask(from, goals));
            Assert.Equal(nearest, bench.Search.GoalReached);
            Assert.Equal(Vector3.Distance(from, goals[nearest]), bench.Search.Cost, 1e-3);
        }
    }

    [Fact]
    public void AGoalOnTheStartsOwnPolygonIsNotTakenBeforeANearerOneElsewhere()
    {
        var bench = new Bench(new ZoneScene.Builder().Floor(0, 0, 45, 14, 0).Build(), NavPolyanyaTests.Small);
        Vector3 from = new(15, 0, 7), here = new(2, 0, 7), next = new(18, 0, 7);
        Assert.Equal(bench.On(from).Polygon, bench.On(here).Polygon);
        Assert.NotEqual(bench.On(from).Polygon, bench.On(next).Polygon);

        Assert.Equal(SearchEnd.Found, bench.Ask(from, [here, next]));

        Assert.Equal(1, bench.Search.GoalReached);
    }

    [Fact]
    public void NoMoreViewsAreKeptThanTheLimitAndTheAnswersStayTheSame()
    {
        // 1,600 tiles of four yalms, and a deck nothing leads to: looking for a way there takes the search through every one of them.
        var scene = new ZoneScene.Builder().Floor(0, 0, 160, 160, 0).Floor(70, 70, 90, 90, 8).Build();
        var bench = new Bench(scene, NavPolyanyaTests.Small with { TileCells = 20 });
        Vector3 from = new(1, 0, 1), to = new(158, 0, 120);
        Assert.Equal(SearchEnd.Found, bench.Ask(from, [to]));
        var cost = bench.Search.Cost;

        Assert.Equal(SearchEnd.NoWay, bench.Ask(from, [new(80, 8, 80)]));

        Assert.InRange(bench.Views.Kept, TileViews.Most / 2, TileViews.Most);
        Assert.Equal(SearchEnd.Found, bench.Ask(from, [to]));
        Assert.Equal(cost, bench.Search.Cost);
    }

    [Fact]
    public void WaysThatAreBehindAllAlongAnEdgeAreNotFollowed()
    {
        // 300 posts on a field and a deck nothing leads to: every post is turned at, and behind it that way soon runs on over ground that some
        // other way is shorter to every point of.
        var bench = new Bench(NavPolyanyaTests.Scattered(7, 140, 300, deck: 8), NavPolyanyaTests.Small);

        Assert.Equal(SearchEnd.NoWay, bench.Ask(new(1, 0, 1), [new(70, 8, 70)]));

        Assert.InRange(bench.Search.Nodes, 1, 15_000);
    }

    /// <summary>
    /// The same ground kept off, there and back: as far one way as the other. A way dropped as behind another that only gets there over ground
    /// kept off would show in one of the two.
    /// </summary>
    [Theory]
    [InlineData(51), InlineData(52), InlineData(53), InlineData(54), InlineData(55), InlineData(56)]
    public void WithGroundKeptOffTheWayIsAsLongThereAsBack(int seed)
    {
        var bench = new Bench(NavPolyanyaTests.Scattered(seed, 58, 60), NavPolyanyaTests.Small);
        var random = new Random(seed);
        var filter = new NavFilter(NavPolyanyaTests.Small);
        var all = new HashSet<long>();
        Vector3 At() => new(58 * random.NextSingle(), 0, 58 * random.NextSingle());
        for (var i = 0; i < 4000; i++) if (bench.TryOn(At()) is { } some) all.Add(some.Polygon);
        var ground = all.Order().ToArray();
        var (ways, longer) = (0, 0);
        for (var i = 0; i < 400; i++)
        {
            if (bench.TryOn(At()) is not { } from || bench.TryOn(At()) is not { } to) continue;
            Assert.Equal(bench.Search.Find(from.Polygon, from.At, [to], filter), bench.Search.Find(to.Polygon, to.At, [from], filter));
            var free = bench.Search.Cost;
            var shut = ground.Where(p => random.Next(100) < 12 && p != from.Polygon && p != to.Polygon).ToHashSet();

            var there = bench.Search.Find(from.Polygon, from.At, [to], filter, shut: shut);
            var cost = bench.Search.Cost;
            var back = bench.Search.Find(to.Polygon, to.At, [from], filter, shut: shut);

            Assert.True(there == back, $"{from.At} to {to.At}, {i}: {there} there, {back} back");
            if (there != SearchEnd.Found) continue;
            Assert.True(Math.Abs(cost - bench.Search.Cost) < 0.001, $"{from.At} to {to.At}, {i}: {cost} there, {bench.Search.Cost} back");
            Assert.True(cost > free - 0.001);
            ways++;
            if (cost > free + 0.1) longer++;
        }
        Assert.True(ways > 60 && longer > 20, $"{ways} ways, {longer} longer for it");
    }

    /// <summary>
    /// The map pools its searches in a bag that keeps what is in it for each thread, so a search that held on to the map would keep it (hundreds of megabytes for a big
    /// zone) as long as the threads that asked live.
    /// </summary>
    [Fact]
    public void AMapNoLongerUsedIsLetGo()
    {
        var map = AskedAndDisposed();

        for (var i = 0; i < 10 && map.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(map.IsAlive);
    }

    // Not inlined: a variable of the test's own would keep it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference AskedAndDisposed()
    {
        using var map = NavPolyanyaTests.Map(NavPolyanyaTests.Scattered(1, 47, 20), NavPolyanyaTests.Small);
        map.WaySearch = WaySearch.Polyanya;
        // The rules a trip asks with know the visit, and with it the map.
        var rules = new NavRules { Report = _ => GC.KeepAlive(map) };
        Assert.True(map.FindPath(new(1, 0, 1), new(46, 0, 46), rules: rules).IsComplete);
        return new WeakReference(map);
    }

    [Fact]
    public void OnceWarmASearchLeavesNoGarbage()
    {
        var bench = new Bench(NavPolyanyaTests.Scattered(4, 58, 60), NavPolyanyaTests.Small);
        Vector3 from = new(1, 0, 1), to = new(57, 0, 57);
        var (start, goals) = (bench.On(from), new[] { bench.On(to) });
        var filter = new NavFilter(NavPolyanyaTests.Small);
        for (var i = 0; i < 3; i++) Assert.Equal(SearchEnd.Found, bench.Search.Find(start.Polygon, from, goals, filter));

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++) bench.Search.Find(start.Polygon, from, goals, filter);

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100);
    }
}
