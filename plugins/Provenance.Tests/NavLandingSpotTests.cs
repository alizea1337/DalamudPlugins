using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// A flight's landing drawn among the spots that work: several used over many trips where several work, none adding more than
/// about 5 yalms of walking over the cheapest, each joined to the goal on foot, within today's number of map searches; exact mode,
/// an exact end and a saved landing land on the first spot as before; a re-plan keeps the landing; and the simulated mount comes
/// down on the spot drawn.
/// </summary>
public class NavLandingSpotTests
{
    /// <summary>
    /// Open ground at height 0 with free air from a yalm up; a roof (ground 3 up, not joined to the rest) where told. Walks and
    /// flights are straight; the flood prices a point by its straight walk. Every search is counted.
    /// </summary>
    private sealed class Field : ITripMaps
    {
        public Func<Vector3, bool> Roof = _ => false;
        public Func<Vector3, bool> FlightReaches = _ => true;
        public bool Floods = true;
        /// <summary>Where the flood out from the goal doesn't reach (outside its circle, past its buffer), though it answers.</summary>
        public Func<Vector3, bool> FloodMisses = _ => false;
        /// <summary>What the flood prices a point at (null: its straight walk).</summary>
        public Func<Vector3, float>? FloodCost;
        /// <summary>Every walk between two points goes this far out to the side halfway (0: straight).</summary>
        public float Detour;
        public bool NorthDoor;
        /// <summary>The underside of what hangs over a point (null: open sky), as the flight map keeps its margin below it.</summary>
        public Func<Vector3, float?> Overhead = _ => null;
        public int Walks, Flights, Flooded;

        private float GroundAt(Vector3 p) => Roof(p) ? 3f : 0f;

        /// <summary>The flight map's room above a line: up to its margin (1.5) below what hangs over it; open sky can't tell.</summary>
        public float? FreeHeight(Vector3 from, Vector3 to)
            => MathF.Min(Overhead(from) ?? float.PositiveInfinity, Overhead(to) ?? float.PositiveInfinity) is var under && float.IsFinite(under)
                ? MathF.Max(0, under - 1.5f - MathF.Max(from.Y, to.Y)) : null;

        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
        {
            Walks++;
            // A roof is an island of its own: nothing walks on or off it.
            var joined = Roof(from) == Roof(to);
            var side = Vector3.Normalize(Vector3.Cross(to - from + new Vector3(1e-3f, 0, 0), Vector3.UnitY));
            Vector3[] way = Detour > 0 && Vector3.Distance(from, to) > 0.1f ? [from, (from + to) / 2 + side * Detour, to] : [from, to];
            // The only way through a 24-yalm building is the door opposite the approach.
            if (NorthDoor && joined && (from == Goal || to == Goal))
            {
                var outside = from == Goal ? to : from;
                if (outside.Z < 12f)
                {
                    way = [Goal, new(0, 0, 16), new(16, 0, 16), new(16, 0, outside.Z), outside];
                    if (to == Goal) Array.Reverse(way);
                }
            }
            return Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready,
                new GroundPath(joined ? PathEnd.Complete : PathEnd.Unreachable, joined ? way : [from], polygons: 2)));
        }

        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);
        public Vector3? Lift(Vector3 point, AirMode mode) => point with { Y = MathF.Max(point.Y, GroundAt(point) + 1) };
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => point with { Y = MathF.Max(point.Y, GroundAt(point) + 1) };

        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode)
        {
            Flights++;
            return FlightReaches(to)
                ? new AirPath(AirEnd.Complete, AirReason.None, [new AirPoint(from, AirMedium.Air), new AirPoint(to, AirMedium.Air)], Vector3.Distance(from, to), 2)
                : new AirPath(AirEnd.NoRoute, AirReason.DifferentRegions, [], 0, 1);
        }

        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, GroundAt(point));
        public bool? SmallIsland(Vector3 point) => Roof(point);
        public bool GroundTurnClear(Vector3 from, Vector3 to) => Roof(from) == Roof(to);
        public bool AirTurnClear(Vector3 from, Vector3 to) => FlightReaches(to);

        public IReadOnlyList<float?>? WalkCosts(Vector3 goal, IReadOnlyList<Vector3> points, float reach)
        {
            Flooded++;
            if (!Floods) return null;
            return points.Select(p => Roof(p) != Roof(goal) || Vector3.Distance(p, goal) > reach || FloodMisses(p) ? (float?)null
                : FloodCost?.Invoke(p) ?? Vector3.Distance(p, goal)).ToArray();
        }
    }

    private static readonly Vector3 Goal = new(0, 0, 0);

    /// <summary>From the ground 150 yalms off, mounting and flying to an NPC (range 1): the flight ends over the goal.</summary>
    private static TripRequest FromAfar() => new(new Vector3(0, 0, -150), Goal, 1f, MayFly: true, MayMount: true, Mounted: false, Flying: false, Diving: false);

    private static TripPlan Plan(ITripMaps maps, TripRequest r, TripVariation variation)
        => TripPlanner.Plan(maps, r, CancellationToken.None, variation: variation).GetAwaiter().GetResult();

    /// <summary>Where the plan's flight comes down, and how far the walk on from there is.</summary>
    private static (Vector3 Landing, float Walk) Landed(TripPlan plan)
    {
        Assert.Null(plan.Failure);
        var flight = plan.Legs[0];
        Assert.Equal(LegKind.Fly, flight.Kind);
        Assert.True(flight.Land);
        var landing = flight.Points[^1] - new Vector3(0, TripPlanner.Hover, 0);
        var walk = plan.Legs.Skip(1).Sum(l => l.Length);
        return (landing, walk);
    }

    [Theory]
    [InlineData(12f)]
    [InlineData(3f)]
    public void AFlightToACoveredGoalEndsOutsideAndWalksToTheOriginalGoal(float roofRadius)
    {
        var maps = new Field { Roof = p => p.Y > 0.5f && MathF.Abs(p.X) < roofRadius && MathF.Abs(p.Z) < roofRadius };
        var plan = Plan(maps, FromAfar(), new TripVariation(1, Exact: true));

        var (landing, walk) = Landed(plan);
        Assert.Equal(0f, landing.Y);
        Assert.True(landing.Z <= -roofRadius, $"landed at {landing}");
        Assert.True(walk >= roofRadius);
        Assert.Equal(Goal, plan.Legs[^1].Points[^1]);
    }

    [Fact]
    public void AFlightFromBehindTheBuildingLandsAtTheDoorOnTheOtherSide()
    {
        var maps = new Field
        {
            NorthDoor = true,
            Roof = p => p.Y > 0.5f && MathF.Abs(p.X) < 12 && MathF.Abs(p.Z) < 12,
        };

        var plan = Plan(maps, FromAfar(), new TripVariation(1, Exact: true));

        var (landing, walk) = Landed(plan);
        Assert.Equal(new Vector3(0.5f, 0, 16f), landing);
        Assert.Equal(Vector3.Distance(Goal, landing), walk, 2);
        Assert.Equal(Goal, plan.Legs[^1].Points[^1]);
    }

    [Fact]
    public void AShortApproachCanLandBesideTheGoalWithoutAnExtraWalk()
    {
        var maps = new Field { Roof = p => p.Y > 0.5f && MathF.Abs(p.X) < 0.8f && MathF.Abs(p.Z) < 0.8f };
        var plan = Plan(maps, FromAfar(), new TripVariation(1, Exact: true));

        var (landing, walk) = Landed(plan);
        Assert.Equal(new Vector3(0, 0, -1.5f), landing);
        Assert.Equal(0f, walk);
        Assert.True(TripPlanner.GetsThere(landing, Goal, FromAfar().Range));
    }

    [Fact]
    public void OverManyTripsSeveralLandingsAreUsedNoneAddsMoreThanFiveYalmsAndEachIsJoinedToTheGoal()
    {
        var maps = new Field();
        var r = FromAfar();
        var landings = new HashSet<(int, int)>();
        for (var seed = 1; seed <= 60; seed++)
        {
            maps.Walks = maps.Flights = maps.Flooded = 0;
            var plan = Plan(maps, r, new TripVariation(seed));
            var (landing, walk) = Landed(plan);
            landings.Add(((int)MathF.Round(landing.X * 2), (int)MathF.Round(landing.Z * 2)));
            // The cheapest landing is under the flight's end, on the goal: none adds more than the window to the walk.
            Assert.True(walk <= LandingChoice.Window + 0.01f, $"seed {seed}: landing at {landing} walks {walk:0.00}");
            Assert.Equal(0f, landing.Y);
            // Joined to the goal on foot: the way ends at the goal (or the landing is beside it already).
            Assert.True(TripPlanner.GetsThere(plan.Legs[^1].Points[^1], Goal, r.Range), $"seed {seed}: ends at {plan.Legs[^1].Points[^1]}");
            // Today's limit: the walk there, the walk from under the flight's end, the walk out from the goal and the landing checks;
            // the flight and one per landing check; one flood.
            Assert.True(maps.Walks <= 3 + TripPlanner.LandingChecks, $"seed {seed}: {maps.Walks} walks");
            Assert.True(maps.Flights <= 1 + TripPlanner.LandingChecks, $"seed {seed}: {maps.Flights} flights");
            Assert.True(maps.Flooded <= 1);
            // In the open the flight found is flown on with a straight hop to the spot drawn: no second flight search.
            Assert.Equal(1, maps.Flights);
            Assert.Equal(landing, plan.Landing);
            Assert.Contains(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"lands at a drawn spot {landing.X:0.00} {landing.Y:0.00} {landing.Z:0.00}"),
                RouteChoice.Line(plan));
        }
        Assert.True(landings.Count >= 4, $"only {landings.Count} landings used over 60 trips");
    }

    [Fact]
    public void TheCheapestLandingIsDrawnMostAndNoneBeyondTheWindowEver()
    {
        float[] costs = [0f, 2.5f, 5f, 5.5f];
        var open = new[] { true, true, true, true };
        var counts = new int[4];
        var draws = new TripRandom(1, TripStream.Landing);
        for (var i = 0; i < 4000; i++) counts[LandingChoice.Pick(costs, open, 0f, draws.NextDouble())]++;
        Assert.True(counts[0] > counts[1] && counts[1] > counts[2], string.Join(", ", counts));
        Assert.Equal(0, counts[3]);
        // Weights 1, 0.625, 0.25: about 53, 33 and 13 per cent.
        Assert.InRange(counts[0] / 4000.0, 0.48, 0.58);
        Assert.Equal(-1, LandingChoice.Pick(costs, [false, false, false, true], 0f, 0.5));
    }

    [Fact]
    public void ALandingWithAnotherPlayerOnItIsLeftOutWhileAFreeOneWorks()
    {
        var maps = new Field();
        // Someone stands on the spot under the flight's end (the goal) and on another cheap spot.
        var crowd = new[] { Goal, new Vector3(1f, 0, 0), new Vector3(0, 0, -1f) };
        var r = FromAfar() with { Occupied = crowd };
        for (var seed = 1; seed <= 60; seed++)
        {
            var (landing, walk) = Landed(Plan(maps, r, new TripVariation(seed)));
            Assert.False(LandingChoice.Crowded(landing, crowd), $"seed {seed}: lands at {landing}");
            Assert.True(walk <= LandingChoice.Window + 0.01f, $"seed {seed}: walks {walk:0.00}");
        }
    }

    [Fact]
    public void SavedRefusalsOnEveryLandingNeverFailTheTrip()
    {
        var maps = new Field();
        var known = new List<Vector3>();
        for (var x = -20; x <= 20; x += 2)
            for (var z = -20; z <= 20; z += 2) known.Add(new Vector3(x, 0, z));
        for (var seed = 1; seed <= 20; seed++)
            Assert.Null(Plan(maps, FromAfar(), new TripVariation(seed) { RefusedKnown = known }).Failure);
    }

    [Fact]
    public void ACrowdedFlightEndIsKeptWhenNoOtherLandingWorks()
    {
        // Someone stands on the spot under the flight's end; every other spot is open on paper but no flight reaches it.
        var maps = new Field { FlightReaches = p => MathF.Abs(p.X) < 0.1f && MathF.Abs(p.Z) < 0.1f };
        var r = FromAfar() with { Occupied = new[] { Goal } };
        for (var seed = 1; seed <= 20; seed++)
        {
            var plan = Plan(maps, r, new TripVariation(seed));
            Assert.Null(plan.Failure);
            Assert.True(Landed(plan).Walk <= LandingChoice.Window + 0.01f);
        }
    }

    [Fact]
    public void WhereEveryLandingIsOccupiedTheChoiceIsAsItWasAndNothingFails()
    {
        var maps = new Field();
        var crowd = new List<Vector3>();
        for (var x = -20; x <= 20; x++)
            for (var z = -20; z <= 20; z++) crowd.Add(new Vector3(x, 0, z));
        var plain = FromAfar();
        var full = plain with { Occupied = crowd };
        for (var seed = 1; seed <= 20; seed++)
        {
            var with = Plan(maps, full, new TripVariation(seed));
            Assert.Null(with.Failure);
            Assert.Equal(Landed(Plan(maps, plain, new TripVariation(seed))).Landing, Landed(with).Landing);
        }
    }

    [Fact]
    public void CrowdedLandingsAreClosedOnlyWhileAFreeOneStaysOpen()
    {
        Vector3[] others = [new(10, 0, 10)];
        Assert.True(LandingChoice.Crowded(new Vector3(10.5f, 0, 10), others));
        Assert.False(LandingChoice.Crowded(new Vector3(12f, 0, 10), others));
        Assert.False(LandingChoice.Crowded(new Vector3(10.5f, 8f, 10), others));

        var open = new[] { true, true, false };
        LandingChoice.LeaveCrowded([true, false, false], open);
        Assert.Equal([false, true, false], open);

        open = [true, true, false];
        LandingChoice.LeaveCrowded([true, true, false], open);
        Assert.Equal([true, true, false], open);
    }

    [Fact]
    public void ExactModeAnExactEndAndASavedLandingLandOnTheFirstSpotAsBefore()
    {
        var maps = new Field();
        foreach (var (r, variation) in new[]
        {
            (FromAfar(), new TripVariation(4, Exact: true)),
            (FromAfar() with { ExactLanding = true }, new TripVariation(4)),
            (FromAfar() with { PreciseEnd = true, Range = 0.3f }, new TripVariation(4)),
            (FromAfar(), new TripVariation(4) { TakeBest = true }),
        })
            for (var seed = 1; seed <= 10; seed++)
            {
                maps.Flooded = 0;
                var plan = Plan(maps, r, variation with { Seed = seed });
                Assert.Equal(Goal, Landed(plan).Landing);
                Assert.Null(plan.Landing);
                Assert.Equal(0, maps.Flooded);
            }

        // Where the ground under the flight's end isn't joined to the goal (a roof over the goal's spot), the first spot out from the
        // goal that works, as before: 1.5 yalms along the walk out.
        var roofed = new Field { Roof = p => MathF.Abs(p.X) < 0.8f && MathF.Abs(p.Z) < 0.8f && p.Y > 0.5f };
        for (var seed = 1; seed <= 5; seed++)
            Assert.Equal(new Vector3(0, 0, -1.5f), Landed(Plan(roofed, FromAfar(), new TripVariation(seed, Exact: true))).Landing);
    }

    /// <summary>
    /// Heritage Found's Electrope Strike aetheryte, as a report found it: the crystal's collider (one no mount lands on) hangs 3.7 yalms
    /// over the base round it, so a mount that comes down beside the crystal can neither be set down nor climb straight out. Here
    /// something hangs 3.7 up over everything within 3 yalms of the goal.
    /// </summary>
    private static Field UnderACrystal() => new() { Overhead = p => p.X * p.X + p.Z * p.Z < 9f ? 3.7f : null };

    [Fact]
    public void AMountIsNeverBroughtDownUnderSomethingHangingLowOverTheGroundEvenAtTheGoal()
    {
        var maps = UnderACrystal();
        // A spot to craft at the aetheryte (within 7) and an NPC under the overhang itself (within 1): every way of choosing a landing.
        foreach (var range in new[] { 7f, 1f })
            foreach (var variation in new[] { new TripVariation(1), new TripVariation(1, Exact: true), new TripVariation(1) { TakeBest = true } })
                for (var seed = 1; seed <= 20; seed++)
                {
                    var r = FromAfar() with { Range = range };
                    var plan = Plan(maps, r, variation with { Seed = seed });
                    var (landing, _) = Landed(plan);
                    Assert.True(new Vector2(landing.X, landing.Z).Length() >= 3f, $"range {range}, {variation with { Seed = seed }}: lands under the overhang at {landing}");
                    Assert.True(TripPlanner.GetsThere(plan.Legs[^1].Points[^1], Goal, r.Range), $"range {range}, seed {seed}: ends at {plan.Legs[^1].Points[^1]}");
                }
    }

    [Fact]
    public void WhereEveryLandingNearIsTightTheMountStillComesDownNearTheGoalAsBefore()
    {
        // Branches 3.7 up over the whole field: no roomy landing anywhere, so the tight ones are taken (the map can't tell a branch
        // from a crystal's collider; a real refusal is handled by the trip).
        var maps = new Field { Overhead = _ => 3.7f };
        foreach (var variation in new[] { new TripVariation(1), new TripVariation(1, Exact: true), new TripVariation(1) { TakeBest = true } })
            for (var seed = 1; seed <= 10; seed++)
            {
                var plan = Plan(maps, FromAfar(), variation with { Seed = seed });
                var (landing, walk) = Landed(plan);
                Assert.True(walk <= LandingChoice.Window + 0.01f, $"seed {seed}: lands at {landing}, walks {walk:0.00}");
                Assert.True(TripPlanner.GetsThere(plan.Legs[^1].Points[^1], Goal, 1f), $"seed {seed}: ends at {plan.Legs[^1].Points[^1]}");
            }
    }

    [Fact]
    public void WhereTheGroundUnderTheFlightsEndWasRefusedAndNoOtherLandingIsReachedTheFlightEndsInTheAirWithinRange()
    {
        // Only the air over the goal is reached; the ground under it refused the mount.
        var maps = new Field { FlightReaches = p => new Vector2(p.X, p.Z).Length() < 0.5f };
        var plan = Plan(maps, FromAfar() with { Range = 7f }, new TripVariation(3) { RefusedLanding = Goal });
        Assert.Null(plan.Failure);
        Assert.Single(plan.Legs);
        Assert.Equal(LegKind.Fly, plan.Legs[0].Kind);
        Assert.False(plan.Legs[0].Land);
        Assert.True(Vector3.Distance(plan.Legs[0].Points[^1], Goal) <= 7f, $"ends at {plan.Legs[0].Points[^1]}");
    }

    [Fact]
    public void InTheAirWithNoWayThroughItTheMountIsNotBroughtStraightDownOnARefusedLanding()
    {
        // No flight anywhere: the last resort comes down straight below, unless the game refused that spot this trip.
        var maps = new Field { FlightReaches = _ => false };
        var r = new TripRequest(new Vector3(0, 10, 0), new Vector3(0, 0, 60), 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var down = Plan(maps, r, new TripVariation(3));
        Assert.Null(down.Failure);
        Assert.Equal(new Vector3(0, 0, 0), down.Legs[0].Points[^1] - new Vector3(0, TripPlanner.Hover, 0));

        var refused = Plan(maps, r, new TripVariation(3) { RefusedLanding = new Vector3(0, 0, 0) });
        Assert.NotNull(refused.Failure);
        Assert.DoesNotContain(refused.Legs, l => l.Land);
    }

    [Fact]
    public void AfterTheGameRefusedALandingNoPlanOfTheTripComesDownNearItAndTheReplayCarriesIt()
    {
        var maps = new Field();
        var refused = new Vector3(0, 0, 0);
        // Refused on this trip, or on an earlier trip to the same place: kept away from alike.
        foreach (var variation in new[] { new TripVariation(1), new TripVariation(1, Exact: true), new TripVariation(1) { TakeBest = true } })
            foreach (var carried in new[] { false, true })
                for (var seed = 1; seed <= 20; seed++)
                {
                    var v = carried ? variation with { Seed = seed, RefusedBefore = refused } : variation with { Seed = seed, RefusedLanding = refused };
                    var plan = Plan(maps, FromAfar(), v);
                    var (landing, _) = Landed(plan);
                    Assert.True(Vector3.Distance(landing, refused) >= LandingChoice.AwayFromRefused, $"{v}: lands at {landing}");
                    Assert.True(TripPlanner.GetsThere(plan.Legs[^1].Points[^1], Goal, 1f), $"{v}: ends at {plan.Legs[^1].Points[^1]}");
                }

        var logged = new TripVariation(5) { RefusedLanding = new Vector3(-216.5f, 31.39f, 123.34f), RefusedBefore = new Vector3(-217f, 31.4f, 124f) };
        var line = TripReplay.Arguments(1191, FromAfar(), logged, null);
        Assert.Contains("--refused-landing -216.5/31.39/123.34", line);
        Assert.Contains("--refused-before -217/31.4/124", line);
        Assert.Equal(logged, TripReplay.Read(line.Split(' ')).Variation);
    }

    [Fact]
    public void WhereTheGroundUnderTheFlightsEndIsntJoinedTheLandingIsDrawnAmongTheGoalsOwnGround()
    {
        // The flight ends over the goal, where the ground is a small roof 3 yalms up, joined to nothing: landings are drawn among
        // the goal's own ground round it.
        var maps = new Field { Roof = p => MathF.Abs(p.X) < 0.8f && MathF.Abs(p.Z) < 0.8f && p.Y > 0.5f };
        var r = FromAfar() with { To = new Vector3(0, 0, 0) };
        var landings = new HashSet<(int, int)>();
        for (var seed = 1; seed <= 40; seed++)
        {
            var plan = Plan(maps, r, new TripVariation(seed));
            var (landing, walk) = Landed(plan);
            Assert.Equal(0f, landing.Y);
            Assert.True(walk <= 1.5f + LandingChoice.Window + 0.01f, $"seed {seed}: walks {walk:0.00}");
            landings.Add(((int)MathF.Round(landing.X * 2), (int)MathF.Round(landing.Z * 2)));
        }
        Assert.True(landings.Count >= 3, $"only {landings.Count} landings");
    }

    [Fact]
    public void ASpotTheFlightDoesntReachIsNeverLandedOnAndWithoutAFloodTheWalkOutStillPricesThem()
    {
        // No flight reaches the spots east of the goal; the map can't flood either (prices from the walk out and straight across).
        var maps = new Field { FlightReaches = p => p.X < 0.5f, Floods = false };
        var r = FromAfar();
        var used = new HashSet<(int, int)>();
        for (var seed = 1; seed <= 40; seed++)
        {
            var (landing, walk) = Landed(Plan(maps, r, new TripVariation(seed)));
            Assert.True(landing.X < 0.5f, $"seed {seed}: landed east at {landing}");
            Assert.True(walk <= LandingChoice.Window + 0.01f);
            used.Add(((int)MathF.Round(landing.X * 2), (int)MathF.Round(landing.Z * 2)));
        }
        Assert.True(used.Count >= 3, $"only {used.Count} landings");
    }

    [Fact]
    public void ASpotTheFloodDoesntReachIsLeftOutNotPricedAsTheCrowFlies()
    {
        // The flood answers but doesn't reach the spots west of the goal (as past its buffer): they are never landed on, though straight
        // across they are as near as any.
        var maps = new Field { FloodMisses = p => p.X < -0.5f };
        var r = FromAfar();
        for (var seed = 1; seed <= 40; seed++)
        {
            var (landing, _) = Landed(Plan(maps, r, new TripVariation(seed)));
            Assert.True(landing.X >= -0.5f, $"seed {seed}: landed at {landing}, which the flood didn't reach");
        }
    }

    [Fact]
    public void WithNoLandingUnderTheFlightsEndTheDrawLeavesChecksForTheFirstSpotThatWorks()
    {
        // The flight ends over a small roof, joined to nothing. The flood prices every spot as on the goal, but each real walk goes a long
        // way round, so every spot drawn fails its walk: the search for the first spot that works still has checks of its own and lands.
        var maps = new Field { Roof = p => MathF.Abs(p.X) < 0.8f && MathF.Abs(p.Z) < 0.8f && p.Y > 0.5f, FloodCost = _ => 0f, Detour = 12f };
        var r = FromAfar();
        for (var seed = 1; seed <= 10; seed++)
        {
            maps.Walks = 0;
            var plan = Plan(maps, r, new TripVariation(seed));
            var (landing, _) = Landed(plan);
            Assert.Equal(0f, landing.Y);
            Assert.Null(plan.Landing);
            Assert.True(maps.Walks <= 3 + TripPlanner.LandingChecks, $"seed {seed}: {maps.Walks} walks");
        }
    }

    [Fact]
    public void AStuckRePlanForgetsTheLandingAndNoLaterPlanDrawsOneNearIt()
    {
        var maps = new Field();
        var r = FromAfar();
        var checkedAway = 0;
        for (var seed = 1; seed <= 20; seed++)
        {
            var trip = new Trip(r, seed, openAhead: null);
            var plan = Plan(maps, r, trip.Variation);
            var (landing, _) = Landed(plan);
            // Landed, then stuck on the walk on: a step aside, then the way from there is asked for.
            var walk = new TripLeg(LegKind.Walk, [landing, Goal + new Vector3(0, 0, 30)]);
            trip.Planned(plan with { Legs = [.. plan.Legs.SkipWhile(l => l.Kind != LegKind.Fly)], MountFirst = false }, 0); // on the flight: the trip has been on it
            trip.Planned(plan with { Legs = [walk, new TripLeg(LegKind.Walk, [Goal + new Vector3(0, 0, 30), Goal])] }, 0);
            // Something the map doesn't know of holds the character where it came down.
            for (var t = 0.0; t < 30 && trip.Phase != TripPhase.Replanning && !trip.Over; t += 1 / 30.0)
                trip.Tick(new TripSense(t, landing, 0, Mounted: false, Flying: false, Diving: false, Busy: false));
            Assert.Equal(TripPhase.Replanning, trip.Phase);
            Assert.Null(trip.Variation.Landing);
            Assert.Equal(landing, trip.Variation.BlockedLanding);
            // A later plan from the air (a map change, a new goal close by) draws nowhere near it, with the trip's own draws or others.
            var again = r with { From = new Vector3(0, 30, -70), Mounted = true, Flying = true };
            foreach (var other in new[] { seed, seed + 1000 })
            {
                var (next, _) = Landed(Plan(maps, again, trip.Variation with { Seed = other, TakeBest = false }));
                Assert.True(Vector3.Distance(next, landing) >= LandingChoice.AwayFromBlocked, $"seed {seed}: landed at {next}, {Vector3.Distance(next, landing):0.00} from where it got stuck");
                checkedAway++;
            }
        }
        Assert.Equal(40, checkedAway);
        var kept = new TripVariation(5) { BlockedLanding = new Vector3(1.5f, 0, -2.25f) };
        var logged = TripReplay.Arguments(132, r, kept, null);
        Assert.Contains("--blocked-landing 1.5/0/-2.25", logged);
        Assert.Equal(kept, TripReplay.Read(logged.Split(' ')).Variation);
    }

    /// <summary>
    /// Stuck on foot before the take-off, then a re-plan that walks instead: getting stuck again on that walk still says nothing about a
    /// landing the trip never flew to.
    /// </summary>
    /// <summary>
    /// A trip that has flown once and is re-planned with a new landing for a second flight: getting stuck on foot before that take-off
    /// says nothing against the new landing.
    /// </summary>
    [Fact]
    public void ANewLandingForALaterFlightIsNotBlockedByBeingStuckBeforeItsTakeOff()
    {
        var maps = new Field();
        var r = FromAfar();
        var trip = new Trip(r, 3, openAhead: null);
        var plan = Plan(maps, r, trip.Variation);
        trip.Planned(plan with { MountFirst = false }, 0); // on the first flight
        var (landing, _) = Landed(plan);
        var second = landing + new Vector3(4, 0, 4);
        var walk = new TripLeg(LegKind.Walk, [r.From, r.From + new Vector3(0, 0, 30)]);
        var secondFlight = plan.Legs[0] with { Points = [.. plan.Legs[0].Points.Take(plan.Legs[0].Points.Count - 1), second + new Vector3(0, TripPlanner.Hover, 0)] };
        trip.Planned(plan with { Legs = [walk, secondFlight], Landing = second, MountFirst = false }, 0);
        for (var t = 0.0; t < 30 && trip.Phase != TripPhase.Replanning && !trip.Over; t += 1 / 30.0)
            trip.Tick(new TripSense(t, r.From, 0, Mounted: false, Flying: false, Diving: false, Busy: false));
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Null(trip.Variation.BlockedLanding);
    }

    [Fact]
    public void AWalkReplannedAfterBeingStuckBeforeTheTakeOffNeverBlocksTheLanding()
    {
        var maps = new Field();
        var r = FromAfar();
        var trip = new Trip(r, 3, openAhead: null);
        var plan = Plan(maps, r, trip.Variation);
        var (landing, _) = Landed(plan);
        var walk = new TripLeg(LegKind.Walk, [r.From, r.From + new Vector3(0, 0, 30)]);
        trip.Planned(plan with { Legs = [walk, .. plan.Legs], MountFirst = false }, 0);
        // Before reaching the take-off, a re-plan (after a step aside, a map change) walks the whole way: no flight leg at all.
        trip.Planned(plan with { Legs = [new TripLeg(LegKind.Walk, [r.From, r.From + new Vector3(0, 0, 60)])], MountFirst = false }, 0);
        for (var t = 0.0; t < 30 && trip.Phase != TripPhase.Replanning && !trip.Over; t += 1 / 30.0)
            trip.Tick(new TripSense(t, r.From, 0, Mounted: false, Flying: false, Diving: false, Busy: false));
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(landing, trip.Variation.Landing);
        Assert.Null(trip.Variation.BlockedLanding);
    }

    /// <summary>
    /// Stuck on foot on the way to the take-off: nothing there says a word against the landing drawn for the flight still ahead, so
    /// the trip keeps it and no later plan is kept away from it.
    /// </summary>
    [Fact]
    public void StuckOnFootBeforeTheTakeOffKeepsTheLanding()
    {
        var maps = new Field();
        var r = FromAfar();
        for (var seed = 1; seed <= 10; seed++)
        {
            var trip = new Trip(r, seed, openAhead: null);
            var plan = Plan(maps, r, trip.Variation);
            var (landing, _) = Landed(plan);
            Assert.Contains(plan.Legs, l => l.Kind == LegKind.Fly);
            // A walk first (to where the flight starts), then the flight.
            var walk = new TripLeg(LegKind.Walk, [r.From, r.From + new Vector3(0, 0, 30)]);
            trip.Planned(plan with { Legs = [walk, .. plan.Legs], MountFirst = false }, 0);
            for (var t = 0.0; t < 30 && trip.Phase != TripPhase.Replanning && !trip.Over; t += 1 / 30.0)
                trip.Tick(new TripSense(t, r.From, 0, Mounted: false, Flying: false, Diving: false, Busy: false));
            Assert.Equal(TripPhase.Replanning, trip.Phase);
            Assert.Equal(landing, trip.Variation.Landing);
            Assert.Null(trip.Variation.BlockedLanding);
        }
    }

    [Fact]
    public void ARePlanKeepsTheLandingAndTheReplayCarriesIt()
    {
        var maps = new Field();
        var r = FromAfar();
        var moved = 0;
        for (var seed = 1; seed <= 20; seed++)
        {
            var trip = new Trip(r, seed, openAhead: null);
            var plan = Plan(maps, r, trip.Variation);
            var (landing, _) = Landed(plan);
            trip.Planned(plan, 0);
            Assert.Equal(landing, trip.Variation.Landing);
            if (landing != Goal) moved++;
            // Planned again from the air halfway there (a map change, a new goal close by): the same landing.
            var again = r with { From = new Vector3(0, 30, -70), Mounted = true, Flying = true };
            var replanned = Landed(Plan(maps, again, trip.Variation)).Landing;
            Assert.True(Vector3.Distance(landing, replanned) < 0.01f, $"seed {seed}: landed at {landing}, then at {replanned}");
            // It is the kept landing that holds, not only the same draws: with other draws it lands there all the same.
            var otherDraws = Landed(Plan(maps, again, trip.Variation with { Seed = seed + 1000 })).Landing;
            Assert.True(Vector3.Distance(landing, otherDraws) < 0.01f, $"seed {seed}: landed at {landing}, with other draws at {otherDraws}");
        }
        Assert.True(moved > 0, "every trip landed on the goal itself");
        var kept = new TripVariation(5) { Landing = new Vector3(1.5f, 0, -2.25f) };
        var logged = TripReplay.Arguments(132, r with { ExactLanding = true }, kept, null);
        Assert.Contains("--landing 1.5/0/-2.25", logged);
        Assert.Contains("--exact-landing", logged);
        var read = TripReplay.Read(logged.Split(' '));
        Assert.Equal(kept, read.Variation);
        Assert.True(read.Request.ExactLanding);
    }

    [Fact]
    public void TheLandingApproachStaysStraightOverWhicheverSpotIsDrawn()
    {
        var maps = new Field();
        var r = FromAfar();
        for (var seed = 1; seed <= 30; seed++)
        {
            var flight = Plan(maps, r, new TripVariation(seed)).Legs[0];
            var landing = flight.Points[^1] - new Vector3(0, TripPlanner.Hover, 0);
            // The corner over the landing is where the flight map's way ends, straight above the spot: the last stretch goes
            // straight down onto it, and the stretch into that corner is the flight map's own (pinned, never bowed).
            Assert.Equal(landing with { Y = 1 }, flight.Points[^2]);
            Assert.Contains(flight.Points.Count - 2, flight.Pinned);
        }
    }

    [Fact]
    public void TheGroundMapFloodsWalkingCostsOutFromTheGoalRoundWallsAndNotOntoAnotherFloor()
    {
        // Open ground with a wall 20 yalms wide 5 yalms north of the goal, and a deck 4 yalms up to the east joined to nothing.
        var scene = new ZoneScene.Builder()
            .Floor(-40, -40, 40, 40, 0)
            .Block(new Vector3(-10, 0, 5), new Vector3(10, 3, 5.6f))
            .Block(new Vector3(15, 4, -5), new Vector3(25, 4.3f, 5))
            .Build();
        var settings = GroundSettings.Game with { TileCells = 200, MaxEdgeLength = 0 };
        using var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        var goal = new Vector3(0, 0, 0);
        Vector3[] points = [new(-3, 0, -2), new(0, 0, 10), new(20, 4.3f, 0), new(300, 0, 300)];
        var costs = ground.WalkCosts(goal, points, 40f);
        Assert.NotNull(costs);
        // In the open: about the straight walk (portal to portal adds a little, never less).
        Assert.InRange(costs[0]!.Value, Vector3.Distance(goal, points[0]) - 0.05f, Vector3.Distance(goal, points[0]) + 1.5f);
        // Behind the wall: round its end, at least as long as the real walk round it less a hair, far more than straight across.
        var round = ground.FindPath(goal, points[1]);
        Assert.Equal(PathEnd.Complete, round.End);
        Assert.True(costs[1]!.Value >= round.Length - 0.5f && costs[1]!.Value > 20f, $"behind the wall: {costs[1]} (walk {round.Length:0.0})");
        // Up on the deck (not joined) and off the map: none.
        Assert.Null(costs[2]);
        Assert.Null(costs[3]);
        // From a goal off the map: no answer at all.
        Assert.Null(ground.WalkCosts(new Vector3(300, 0, 300), points, 40f));
    }

    /// <summary>The mounted character in the air: flies along the trip's heading and pitch, comes down where it is when it lands.</summary>
    private sealed class Pilot(Vector3 at)
    {
        public double T;
        public Vector3 At = at;
        public float Facing;
        public bool Flying = true;
        private double? landAt;

        public void Step(Trip trip, double dt)
        {
            var o = trip.Tick(new TripSense(T, At, Facing, Mounted: true, Flying: Flying, Diving: false, Busy: false));
            if (o.Press == TripPress.Dismount && Flying) landAt ??= T + 0.8;
            if (landAt is { } down && T >= down)
            {
                Flying = false;
                landAt = null;
                At.Y = 0;
            }
            if (o.Move)
            {
                var dir = Heading.Direction(o.Heading);
                var speed = Flying ? 20f : 12f;
                At += (Flying ? new Vector3(dir.X * MathF.Cos(o.Pitch), MathF.Sin(o.Pitch), dir.Z * MathF.Cos(o.Pitch)) : dir) * (speed * (float)dt);
                Facing = o.Heading;
            }
            T += dt;
        }
    }

    [Fact]
    public void TheSimulatedMountComesDownOnTheSpotDrawn()
    {
        var maps = new Field();
        var r = new TripRequest(new Vector3(0, 20, -60), Goal, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var away = 0;
        for (var seed = 1; seed <= 12; seed++)
        {
            var trip = new Trip(r, seed, openAhead: null);
            var plan = Plan(maps, r, trip.Variation);
            var (landing, _) = Landed(plan);
            if (landing != Goal) away++;
            var pilot = new Pilot(r.From);
            trip.Planned(plan, 0);
            for (var i = 0; i < 60 * 30 && !trip.Over && pilot.Flying; i++) pilot.Step(trip, 1 / 30.0);
            Assert.False(pilot.Flying, $"seed {seed}: never came down ({trip.Phase} {trip.Failure})");
            Assert.True(Vector2.Distance(new(pilot.At.X, pilot.At.Z), new(landing.X, landing.Z)) <= 1.2f, $"seed {seed}: came down at {pilot.At}, drawn {landing}");
        }
        Assert.True(away > 0, "every trip landed on the goal itself");
    }
}
