using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Links;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The links above the map: a zone's links from the shipped table, and the search that strings walks and links (lifts,
/// ferries, shards, cosmoliners, a ward's other half) into one way, costed by travel time, never by gil.
/// </summary>
public class NavLinkPlannerTests
{
    private static readonly IReadOnlyList<uint> NoQuests = Array.Empty<uint>();

    private static WarpLink Warp(uint row, Vector3 from, Vector3 to, LinkTableKind kind = LinkTableKind.Lift, int gil = 0, bool inside = false, uint territory = 128)
        => new(territory, kind, row, new LinkHolder(LinkTrigger.Npc, 1000000 + row), from, to, "", "", gil, NoQuests, inside, 0);

    private static NetworkStop Stop(uint row, Vector3 at, int half = 0, bool arrivalOnly = false)
        => new(new LinkHolder(LinkTrigger.Object, 2000000 + row), at, at + new Vector3(2, 0, 0), row, 100 + row, 0, half, arrivalOnly);

    [Fact]
    public void AZonesWarpsBecomeOneWayLinksNamedByTheirRow()
    {
        var table = new LinkTable(new[] { Warp(131092, new(8, 40, 17), new(-10, 91, -16)), Warp(131093, new(-7, 91, -16), new(9, 40, 15)), Warp(5, default, default, territory: 129) },
            Array.Empty<LinkNetwork>());

        var links = ZoneLinks.Of(table, 128);

        Assert.Equal(new[] { 131092u, 131093u }, links.Select(l => l.Id).OrderBy(i => i));
        var up = links.Single(l => l.Id == 131092);
        Assert.Equal((131092u, LinkTableKind.Lift), (up.Warp, up.Kind));
        Assert.Equal(new Vector3(-10, 91, -16), up.To);
    }

    [Fact]
    public void ANetworkLinksEveryStopToEveryOtherButNeverFromAnArrivalPoint()
    {
        var net = new LinkNetwork(128, LinkTableKind.Shard, new[]
        {
            Stop(1, new(0, 0, 0)), Stop(2, new(100, 0, 0)), Stop(3, new(0, 0, 100), arrivalOnly: true),
        });
        var links = ZoneLinks.Of(new LinkTable(Array.Empty<WarpLink>(), new[] { net }), 128);

        Assert.Equal(4, links.Count);
        Assert.DoesNotContain(links, l => l.FromStop == 3);
        var oneToThree = links.Single(l => l.FromStop == 1 && l.Stop == 3);
        Assert.Equal(new Vector3(0, 0, 0), oneToThree.From);
        Assert.Equal(new Vector3(2, 0, 100), oneToThree.To);
        Assert.Equal(103u, oneToThree.Place);
        Assert.True(oneToThree.ToGate);
        Assert.False(links.Single(l => l.FromStop == 1 && l.Stop == 2).ToGate);
        Assert.Equal(links.Count, links.Select(l => l.Id).Distinct().Count());
        Assert.DoesNotContain(links, l => l.Id is >= 1 and < 0x8000_0000u);
    }

    [Fact]
    public void AWardsTwoHalvesAreANewInstanceAndItsPlazasAreNot()
    {
        var ward = new LinkNetwork(340, LinkTableKind.HousingShard, new[] { Stop(1, new(0, 0, 0)), Stop(2, new(50, 0, 0)), Stop(3, new(600, 0, 600), half: 1) });
        var links = ZoneLinks.Of(new LinkTable(Array.Empty<WarpLink>(), new[] { ward }), 340);

        Assert.False(links.Single(l => l.FromStop == 1 && l.Stop == 2).NewInstance);
        Assert.True(links.Single(l => l.FromStop == 1 && l.Stop == 3).NewInstance);
    }

    /// <summary>Walks as plain answers: straight, unless a wall says otherwise; every walk asked for is counted.</summary>
    private sealed class FakeWalks : ILinkWalks
    {
        /// <summary>Whether one walks from a to b; by default anywhere.</summary>
        public Func<Vector3, Vector3, bool> Open = (_, _) => true;
        /// <summary>How long the walk is; by default straight.</summary>
        public Func<Vector3, Vector3, float> Length = Vector3.Distance;
        public bool Passing;
        public readonly List<(Vector3, Vector3)> Asked = new();

        public Task<LinkWalkAnswer> Walk(Vector3 from, Vector3 to, float range, CancellationToken cancel)
        {
            Asked.Add((from, to));
            if (!Open(from, to)) return Task.FromResult(new LinkWalkAnswer(null, Passing));
            return Task.FromResult(new LinkWalkAnswer(new LinkWalk(new[] { from, to }, Length(from, to)), false));
        }
    }

    private static NavLink Link(uint id, Vector3 from, Vector3 to, LinkTableKind kind = LinkTableKind.Lift, int gil = 0, bool inside = false)
        => new(id, 128, kind, new LinkHolder(LinkTrigger.Npc, id), from, to, id, 0, 0, gil, NoQuests, inside, 0, false, 0, "");

    private static LinkRoutePlan Plan(FakeWalks walks, Vector3 from, Vector3 to, params NavLink[] links)
        => LinkPlanner.Plan(walks, from, to, 1f, links, CancellationToken.None).GetAwaiter().GetResult();

    [Fact]
    public void SolutionNineCanChainTheReturnFromRecreationAndTheNorthboundPad()
    {
        var walks = new FakeWalks { Open = (a, b) => MathF.Abs(a.Y - b.Y) < 5 };
        var pads = ZoneLinks.Of(new LinkTable([], []), 1186);
        var plan = Plan(walks, new(250, 60, 0), new(0, 38, -220), pads.ToArray());

        var route = Assert.IsType<LinkRoute>(plan.Route);
        Assert.Equal(new uint[] { 10611861, 10611862 }, route.Links.Select(l => l.Id));
    }

    [Fact]
    public void AWalkThatIsShortestNeedsNoLink()
    {
        var walks = new FakeWalks();
        var plan = Plan(walks, new(0, 0, 0), new(30, 0, 0), Link(1, new(5, 0, 0), new(300, 0, 0)));

        var route = Assert.IsType<LinkRoute>(plan.Route);
        Assert.Empty(route.Links);
        Assert.Single(route.Walks);
        // The link's far end is no nearer: it was never even walked to.
        Assert.Single(walks.Asked);
    }

    /// <summary>Up a cliff: the walk round is this long; the lift beside the start lands beside the goal.</summary>
    private static LinkRoute? UpTheCliff(float round)
    {
        static bool Top(Vector3 p) => p.Y > 5;
        var walks = new FakeWalks { Length = (a, b) => Top(a) != Top(b) ? round : Vector3.Distance(a, b) };
        return Plan(walks, new(0, 0, 0), new(10, 8, 0), Link(131092, new(3, 0, 0), new(3, 8, 2))).Route;
    }

    [Fact]
    public async Task AHolderSharesOneWalkPerBoardingRule()
    {
        var walks = new FakeWalks { Open = (_, _) => false };
        var lift = Link(1, new(5, 0, 0), new(90, 0, 0));
        var elevator = lift with { Id = 2, Kind = LinkTableKind.Elevator };
        var ferry = lift with { Id = 3, Kind = LinkTableKind.Ferry };
        var transporter = lift with { Id = 4, Kind = LinkTableKind.Teleporter };

        await LinkPlanner.Plan(walks, Vector3.Zero, new(100, 0, 0), 1f, [lift, elevator, ferry, transporter], default);

        Assert.Equal(2, walks.Asked.Count(pair => pair.Item2 == lift.From));
    }

    [Fact]
    public void ALiftIsTakenWhenItSavesMoreThanItsRideTakes()
    {
        var route = UpTheCliff(600)!;

        Assert.Equal(new[] { 131092u }, route.Links.Select(l => l.Id));
        Assert.Equal(2, route.Walks.Count);
        Assert.Equal(new Vector3(3, 0, 0), route.Walks[0].Points[^1]);
        Assert.Equal(new Vector3(3, 8, 2), route.Walks[1].Points[0]);
    }

    [Fact]
    public void ALinkIsPricedByTheTimeHandedInWhenThereIsOne()
    {
        static bool Top(Vector3 p) => p.Y > 5;
        var walks = new FakeWalks { Length = (a, b) => Top(a) != Top(b) ? 600 : Vector3.Distance(a, b) };
        var lift = Link(131092, new(3, 0, 0), new(3, 8, 2));

        // Measured at two minutes: walking the 600 yalms round is quicker than waiting for it.
        var slow = LinkPlanner.Plan(walks, new(0, 0, 0), new(10, 8, 0), 1f, new[] { lift }, CancellationToken.None, cost: _ => 120 * 6f)
            .GetAwaiter().GetResult();

        Assert.Empty(slow.Route!.Links);
    }

    [Fact]
    public void ALiftIsNotTakenWhenTheWalkRoundIsQuicker()
    {
        // The ride's time, walked, is more than the 70 yalms round.
        Assert.Empty(UpTheCliff(70)!.Links);
    }

    [Fact]
    public void AGoalNoWalkReachesIsReachedByAFerryWhateverItCosts()
    {
        var walks = new FakeWalks { Open = (a, b) => a.X < 500 == b.X < 500 };
        var ferry = Link(131100, new(10, 0, 0), new(900, 0, 0), LinkTableKind.Ferry, gil: 40);

        var route = Plan(walks, new(0, 0, 0), new(950, 0, 0), ferry).Route!;

        Assert.Equal(131100u, Assert.Single(route.Links).Id);
    }

    [Fact]
    public void LinksChainAcrossAZone()
    {
        // Three islands joined by two ferries.
        var walks = new FakeWalks { Open = (a, b) => Island(a) == Island(b) };
        static int Island(Vector3 p) => p.X < 500 ? 0 : p.X < 1500 ? 1 : 2;
        var first = Link(1, new(10, 0, 0), new(600, 0, 0), LinkTableKind.Ferry);
        var second = Link(2, new(700, 0, 0), new(1600, 0, 0), LinkTableKind.Ferry);
        var back = Link(3, new(650, 0, 0), new(20, 0, 0), LinkTableKind.Ferry);

        var route = Plan(walks, new(0, 0, 0), new(1700, 0, 0), back, second, first).Route!;

        Assert.Equal(new[] { 1u, 2u }, route.Links.Select(l => l.Id));
        Assert.Equal(3, route.Walks.Count);
    }

    [Fact]
    public void AWarpIntoABuildingIsTakenOnlyWhenTheGoalIsInside()
    {
        // The guild's door leads down into the guild; from inside, the guild's back door comes out near the goal.
        var walks = new FakeWalks { Open = (a, b) => Inside(a) == Inside(b) };
        static bool Inside(Vector3 p) => p.Y < -100;
        var enter = Link(10, new(5, 0, 0), new(5, -130, 0), LinkTableKind.Interior, inside: true);
        var backDoor = Link(11, new(8, -130, 0), new(400, 0, 0), LinkTableKind.Interior);

        // Never as a shortcut through: the goal outside is walked to the long way.
        var outside = Plan(walks, new(0, 0, 0), new(410, 0, 0), enter, backDoor).Route!;
        Assert.Empty(outside.Links);

        // Into the guild, yes.
        var inside = Plan(walks, new(0, 0, 0), new(9, -130, 3), enter, backDoor).Route!;
        Assert.Equal(new[] { 10u }, inside.Links.Select(l => l.Id));
    }

    [Fact]
    public void NoWayAtAllSaysSoAndWhetherTheMapWasStillBeingBuilt()
    {
        var walls = new FakeWalks { Open = (a, b) => Vector3.Distance(a, b) < 1 };
        Assert.Null(Plan(walls, new(0, 0, 0), new(100, 0, 0)).Route);
        Assert.False(Plan(walls, new(0, 0, 0), new(100, 0, 0)).Passing);

        var building = new FakeWalks { Open = (_, _) => false, Passing = true };
        var plan = Plan(building, new(0, 0, 0), new(100, 0, 0), Link(1, new(5, 0, 0), new(90, 0, 0)));
        Assert.Null(plan.Route);
        Assert.True(plan.Passing);
    }

    [Fact]
    public async Task AStopsWalkIsWorkedOutOnceForAllItsLinks()
    {
        // A town's aethernet: twelve stops, each linked to every other, the goal beyond a wall that only stop 12 is past.
        var stops = Enumerable.Range(1, 12).Select(i => Stop((uint)i, new Vector3(i * 40, 0, 0))).ToArray();
        var links = ZoneLinks.Of(new LinkTable(Array.Empty<WarpLink>(), new[] { new LinkNetwork(128, LinkTableKind.Shard, stops) }), 128);
        var walks = new FakeWalks { Open = (a, b) => a.Z < 100 == b.Z < 100 || a.X > 470 && b.X > 470 };

        var plan = await LinkPlanner.Plan(walks, new(0, 0, 0), new(480, 0, 200), 1f, links, CancellationToken.None);

        Assert.NotNull(plan.Route);
        Assert.Equal(12u, Assert.Single(plan.Route!.Links).Stop);
        // Never one walk per link (132 of them): the walks asked for stay well under that.
        Assert.InRange(walks.Asked.Count, 1, LinkPlanner.MostWalks);
        Assert.Equal(walks.Asked.Count, walks.Asked.Distinct().Count());
    }

    [Fact]
    public void TheCostIsTheRidesTimeNeverItsGil()
    {
        var ferry = Link(1, default, new(100, 0, 0), LinkTableKind.Ferry, gil: 40);
        var free = ferry with { Gil = 0 };
        Assert.Equal(free.Cost, ferry.Cost);
        Assert.True(ferry.Cost > 0);
    }
}
