using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

[Collection("Map building")]
public class SahaginSearchTests
{
    private const uint Keys = 65536 + 1383, Moon = 65536 + 1398, Zone = 138;
    private static readonly Vector3 Aleport = new(268.5838f, -22.75f, 219.4611f);
    private static readonly ScriptSpot KeyArea = new(4629566, Zone, new(-182.561f, -50.5566f, -87.781f), 0, true);
    private static readonly ScriptSpot[] Sentries =
    [
        new(4629559, Zone, new(-221.9f, -39.5992f, -113.556f), 767, false),
        new(4629560, Zone, new(-198.447f, -37.8984f, -120.347f), 767, false),
        new(4629561, Zone, new(-188.884f, -41.1935f, -42.8298f), 767, false),
        new(4629562, Zone, new(-156.508f, -38.8226f, -49.2776f), 767, false),
        new(4629563, Zone, new(-153.165f, -35.3238f, -72.5551f), 767, false),
        new(4629564, Zone, new(-173.564f, -35.5898f, -98.1439f), 767, false),
        new(4629565, Zone, new(-140.3f, -32.809f, -104.566f), 767, false),
    ];

    private static QuestScript Salvation(bool missingSites = false, Action<uint>? missingRows = null)
    {
        var args = new List<(string Name, uint Value)>();
        var rows = new List<ListenerRow>();
        for (var i = 0; i < Sentries.Length; ++i)
        {
            var npc = 1008816u + (uint)i;
            args.Add(($"ACTOR{i + 1}", npc));
            args.Add(($"ENEMY{i}", Sentries[i].Level));
            rows.Add(new(npc, 0, 0, 1, 1));
            rows.Add(new(767, 3, Sentries[i].Level, 9, 1));
        }
        ScriptSpot? Level(uint id) => missingSites ? null : Sentries.FirstOrDefault(p => p.Level == id);
        return new QuestScript
        {
            Quest = Keys, Giver = 1005938,
            Todos = [new(0, 1, 3, Enumerable.Repeat(KeyArea, 7).ToArray(), "Obtain manacle keys from Sahagin sentries.")],
            Enemies = EnemyRules.Read(args, rows, Level),
            Sahagin = SahaginSearch.Read(Keys, name => args.FirstOrDefault(a => a.Name == name).Value, rows, Level, missingRows),
        };
    }

    private static StepSnapshot Journal(QuestScript q, Vector3 player, byte flags = 0, params StepObject[] objects) => new()
    {
        Quest = q.Quest, Accepted = true, Sequence = 1, AcceptJob = 31, Job = 31, Fighter = true,
        Territory = Zone, Player = player, Variables = [0, 0, 0, 0, 0, flags], Objects = objects,
        Markers = q.Todos[0].Spots.Select(p => new StepMarker(Zone, p.Position, p.Area ? q.Quest == Keys ? 50 : 20 : 1,
            p.Area ? 60491u : 71026u, p.Level, 0)).ToArray(),
    };

    [Fact]
    public void FromAleportLookForASentryOnLandInsteadOfTheSevenIdenticalMarkersBelowIt()
    {
        var q = Salvation();
        var plan = StepRules.Decide(q, Journal(q, Aleport), new StepMemory(), DateTime.UnixEpoch);
        Assert.Equal(StepKind.Go, plan.Kind);
        Assert.Equal(Sentries[3].Level, plan.Level);
        Assert.Equal(Sentries[3].Position, plan.Spot);
        Assert.InRange(plan.Within, 1, 4);
    }

    [Fact]
    public void ResumingInCombatOnAGathererDoesNotFollowASubmergedMarker()
    {
        foreach (var (q, from, expected) in new[]
        {
            (Salvation(), Aleport, Sentries[3]),
            (Shadow(), Aleport, Ferry),
            (Shadow(), new Vector3(-815.47375f, -42.068264f, 690.426f), Ranges[2]),
        })
        {
            var s = new StepSnapshot
            {
                Quest = q.Quest, Accepted = true, Sequence = 1, AcceptJob = 31, Job = 16, Fighter = false,
                Territory = Zone, Player = from, ScriptRead = false, InCombat = true,
                Markers = Journal(q, from).Markers,
            };
            var trip = StepRules.Decide(q, s, new StepMemory(), DateTime.UnixEpoch);
            Assert.Equal(StepKind.Go, trip.Kind);
            Assert.Equal(expected.Level, trip.Level);
            Assert.Equal(expected.Position, trip.Spot);
            Assert.DoesNotContain(s.Markers, marker => marker.IsArea && marker.Position == trip.Spot);
        }
    }

    [Fact]
    public void OnlyAnUnfinishedMarkedSentryCanTakeOverFromTheSearch()
    {
        var q = Salvation();
        StepObject Sentry(int i) => new((ulong)i + 1, 1008816u + (uint)i, StepObjectKind.Npc, "Sahagin sentry",
            Sentries[i].Position, 71026, true, true);
        var s = Journal(q, Sentries[0].Position, 0x80, Sentry(0), Sentry(1) with { Icon = 0 },
            Sentry(2) with { BaseId = 1008823 }, Sentry(5));
        var plan = StepRules.Decide(q, s, new StepMemory(), DateTime.UnixEpoch);
        Assert.Equal(StepKind.Talk, plan.Kind);
        Assert.Equal(1008821u, plan.Target!.BaseId);
    }

    [Fact]
    public void ARememberedStepUnderAttackKeepsTheRequiredJobAndOnlyTravelsToSafePlaces()
    {
        foreach (var (q, from, expected) in new[]
        {
            (Salvation(), Aleport, Sentries[3]),
            (Shadow(), Ranges[0].Position + Vector3.UnitX * 5, Ranges[0]),
            (Shadow(missingFerry: true), Aleport, Ferry),
        })
        {
            var s = new StepSnapshot
            {
                Quest = q.Quest, Accepted = true, Sequence = 1, AcceptJob = 31, Job = 16,
                Territory = Zone, Player = from, ScriptRead = true, Remembered = true, InCombat = true,
                Markers = Journal(q, from).Markers,
            };
            var step = StepRules.Decide(q, s, new StepMemory(), DateTime.UnixEpoch);
            Assert.Equal(StepKind.Go, step.Kind);
            Assert.Equal(expected.Level, step.Level);
            Assert.Equal(s.AcceptJob, step.Job);
        }
    }

    [Fact]
    public void EmptySentrySitesAreCheckedOnceAndTheJournalBitsStayInScriptOrder()
    {
        var q = Salvation();
        var s = Journal(q, Sentries[0].Position, 0x82);
        var m = new StepMemory();
        for (var i = 0; i < 5; ++i)
        {
            var plan = StepRules.Decide(q, s, m, DateTime.UnixEpoch);
            Assert.Equal(StepKind.Go, plan.Kind);
            Assert.True(m.Looked.Add(plan.Level));
        }
        Assert.Equal(Sentries[1..6].Select(p => p.Level), m.Looked.Order());
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, s, m, DateTime.UnixEpoch).Kind);
    }

    private static readonly ScriptSpot Ferry = new(4618960, Zone, new(-239.267f, -42.1074f, 15.2418f), 1005946, false);
    private static readonly ScriptSpot West = new(4632733, Zone, new(-804.237f, -47.6543f, 649.746f), 0, true);
    private static readonly ScriptSpot East = new(4632734, Zone, new(-767.801f, -45.0247f, 703.583f), 0, true);
    private static readonly ScriptSpot[] Ranges =
    [
        new(4632565, Zone, new(-811.275f, -41.2462f, 652.599f), 5000000, false),
        new(4632566, Zone, new(-803.426f, -40.6126f, 647.268f), 5000000, false),
        new(4632567, Zone, new(-799.968f, -40.5217f, 656.067f), 5000000, false),
        new(4632568, Zone, new(-767.329f, -37.7699f, 695.901f), 5000000, false),
        new(4632569, Zone, new(-766.181f, -37.5453f, 705.318f), 5000000, false),
        new(4632570, Zone, new(-775.597f, -39.1725f, 706.392f), 5000000, false),
    ];

    private static QuestScript Shadow(uint missing = 0, bool missingSites = false, bool missingFerry = false, Action<uint>? missingRows = null)
    {
        var rows = Ranges.Select(r => new ListenerRow(5000000, 3, r.Level, 10, 1)).ToList();
        var args = Ranges.Select((r, i) => (Name: $"EVENTRANGE{i}", Value: r.Level)).ToDictionary(a => a.Name, a => a.Value);
        if (!missingFerry) args["ACTOR1"] = Ferry.Object;
        rows.Add(new(Ferry.Object, 0, 0, 1, 1));
        return new QuestScript
        {
            Quest = Moon, Giver = 1005939,
            Todos = [new(0, 1, 4, [West, West, West, East, East, East, Ferry], "Find and dispatch Serpent Reavers on Moonshade Isle.")],
            Enemies = [new(315, 0, 1, false, EnemyTask.Defeat), new(317, 0, 1, false, EnemyTask.Defeat)],
            Sahagin = SahaginSearch.Read(Moon, name => args.GetValueOrDefault(name), rows,
                id => missingSites ? null : Ranges.FirstOrDefault(r => r.Level == id && id != missing), missingRows),
        };
    }

    [Fact]
    public void MissingRowsAreLoggedOnceWhenReadingTheScript()
    {
        var logged = new List<uint>();
        Salvation(missingRows: logged.Add);
        Shadow(missingRows: logged.Add);
        Assert.Empty(logged);
        Salvation(missingSites: true, missingRows: logged.Add);
        Shadow(missingSites: true, missingFerry: true, missingRows: logged.Add);
        var q = Shadow(missingFerry: true, missingRows: logged.Add);
        foreach (var from in new[] { Aleport, Ranges[0].Position, Aleport })
            StepRules.Decide(q, Journal(q, from), new StepMemory(), DateTime.UnixEpoch);
        Assert.Equal(new[] { Keys, Moon, Moon }, logged);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EvenWithMissingRowsAGathererUnderAttackOnlyFollowsSafeMarkers(bool remembered)
    {
        foreach (var (q, from) in new[]
        {
            (Salvation(missingSites: true), West.Position),
            (Shadow(missingSites: true), West.Position),
            (Shadow(missingFerry: true), West.Position),
            (Shadow(missingFerry: true), Aleport),
        })
        {
            var s = new StepSnapshot
            {
                Quest = q.Quest, Accepted = true, Sequence = 1, AcceptJob = 31, Job = 16, Fighter = false,
                Territory = Zone, Player = from, Swimming = true, InCombat = true, ScriptRead = remembered, Remembered = remembered,
                Markers = Journal(q, from).Markers,
            };
            var step = StepRules.Decide(q, s, new StepMemory(), DateTime.UnixEpoch);
            Assert.DoesNotContain(s.Markers, marker => marker.IsArea && marker.Position == step.Spot);
            if (q.Sahagin != null && from == West.Position) Assert.True(step.Ashore);
            else if (q.Quest == Moon) Assert.Equal(Ferry.Level, step.Level);
        }
    }

    [Fact]
    public void MissingSitesLeaveTheNormalMarkerSearchInCharge()
    {
        foreach (var q in new[] { Salvation(missingSites: true), Shadow(missingSites: true) })
        {
            Assert.Null(q.Sahagin);
            var s = Journal(q, Aleport);
            var m = new StepMemory();
            Assert.Equal(StepRules.Where(q, s, m), StepRules.Decide(q, s, m, DateTime.UnixEpoch));
        }
    }

    [Fact]
    public void MissingFerryFallsBackOutsideTheIslandButKeepsItsTriggersOnLand()
    {
        var q = Shadow(missingFerry: true);
        var m = new StepMemory();
        var away = Journal(q, Aleport);
        Assert.Equal(StepRules.Where(q, away, m), StepRules.Decide(q, away, m, DateTime.UnixEpoch));
        var here = Journal(q, Ranges[0].Position);
        Assert.Equal(Ranges[0].Level, StepRules.Decide(q, here, m, DateTime.UnixEpoch).Level);
    }

    [Fact]
    public void AfterTheFirstCircleTheRemainingReaversAreReachedThroughTheirOwnTriggers()
    {
        var q = Shadow();
        var m = new StepMemory();
        m.Looked.Add(West.Level);
        // The report shows one defeat, the third flag set, and no active enemy at the west marker.
        var s = Journal(q, new(-805.2613f, -40.737556f, 653.10785f), 0x20);
        var next = StepRules.Decide(q, s, m, DateTime.UnixEpoch);
        Assert.Equal(StepKind.Go, next.Kind);
        Assert.Equal(Ranges[0].Level, next.Level);
        Assert.Equal(Ranges[0].Position, next.Spot);
        Assert.InRange(next.Within, 1, 2.5f);
        Assert.True(next.OnFoot);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyTheSearchSitesRequireTheFullApproachAtTheCorrectHeight(bool island)
    {
        var q = island ? Shadow() : Salvation();
        var centre = island ? Ranges[0].Position : Sentries[0].Position;
        var plan = StepRules.Decide(q, Journal(q, centre), new StepMemory(), DateTime.UnixEpoch);
        Assert.True(plan.ExactSite);
        Assert.True(plan.AtSite(centre + new Vector3(plan.Within, 3f, 0)));
        Assert.True(plan.AtSite(centre - new Vector3(0, 3f, plan.Within)));
        Assert.False(plan.AtSite(centre + new Vector3(0, 3.1f, 0)));
        Assert.False(plan.AtSite(centre - new Vector3(0, 3.1f, 0)));
        Assert.False(plan.AtSite(centre + new Vector3(plan.Within + .25f, 0, 0)));
    }

    [Fact]
    public void TheTripCachesAMissingFloorButLeavesPendingTilesOpenForAnotherLook()
    {
        var row = Sentries[3].Position;
        var floor = row + Vector3.UnitY * 4.5f;
        var calls = 0;
        NavAnswer<Vector3?> Map(Vector3 point, float across, float rise)
            => ++calls == 1 ? new(NavStatus.NotReady, null) : new(NavStatus.Ready, floor);
        float? cached = null;
        Assert.Equal(row.Y, SahaginSearch.TripFloor(row, ref cached, Map));
        Assert.Equal(floor.Y, SahaginSearch.TripFloor(row, ref cached, Map));
        Assert.Equal(floor.Y, SahaginSearch.TripFloor(row, ref cached, Map));
        Assert.Equal(2, calls);

        cached = null;
        Assert.Equal(row.Y, SahaginSearch.TripFloor(row, ref cached, (_, _, _) => new(NavStatus.Ready, null)));
        Assert.Equal(row.Y, SahaginSearch.TripFloor(row, ref cached, Map));
        Assert.Equal(2, calls);
    }

    private static Func<Vector3, float, float, Vector3?> Floors(params Vector3[] points)
        => (point, across, rise) => points
            .Where(p => Math.Abs(point.Y - p.Y) <= rise && StepPlan.InHorizontalRange(p, point, across))
            .OrderBy(p => Vector3.DistanceSquared(p, point)).Select(p => (Vector3?)p).FirstOrDefault();

    private static Func<Vector3, float, float, NavAnswer<Vector3?>> ShoreFloors(params Vector3[] points)
    {
        var floors = Floors(points);
        return (point, across, rise) => new(NavStatus.Ready, floors(point, across, rise));
    }

    [Fact]
    public void TheFloorNearestTheRowWinsOverAHigherWalkableFloor()
    {
        var spot = Sentries[3].Position;
        var lower = spot - Vector3.UnitY;
        var upper = spot + 4f * Vector3.UnitY;
        Assert.Equal(lower.Y, SahaginSearch.FloorHeight(spot, Floors(lower, upper)));
        Assert.Equal(upper.Y, SahaginSearch.FloorHeight(spot + 3f * Vector3.UnitY, Floors(lower, upper)));
    }

    [Fact]
    public void WhenWaterIsClosestTheSearchStillTakesTheNearerOfTwoDryFloors()
    {
        var row = Ranges[0].Position with { Y = -42.1f };
        var floors = Floors(row with { Y = -42.2f }, row with { Y = -41.5f }, row with { Y = -38f });
        Assert.Equal(-41.5f, SahaginSearch.FloorHeight(row, floors));
    }

    [Fact]
    public void TheFloorOfAnOpenAirSiteIsAboveTheSubmergedLayerEvenWhenTheRowIsCloserToWater()
    {
        var spot = Sentries[3].Position;
        var land = spot with { Y = -38.58f };
        var water = spot with { Y = -42.20f };
        Assert.Equal(land.Y, SahaginSearch.FloorHeight(spot - 5f * Vector3.UnitY, Floors(water, land)));
        Assert.Equal(land.Y, SahaginSearch.FloorHeight(spot + 5f * Vector3.UnitY, Floors(water, land)));
        Assert.Null(SahaginSearch.FloorHeight(spot, (_, _, _) => null));
        Assert.Null(SahaginSearch.FloorHeight(spot, (_, _, _) => spot + 15f * Vector3.UnitY));
    }

    [Fact]
    public void TheTriggerAndSentryUseTheWalkableFloorEvenWhenTheLevelHeightIsOff()
    {
        foreach (var (quest, row, offset) in new[] { (Shadow(), Ranges[0], 4.5f), (Salvation(), Sentries[0], -5f) })
        {
            var floor = row.Position + offset * Vector3.UnitY;
            var site = StepRules.Decide(quest, Journal(quest, floor), new StepMemory(), DateTime.UnixEpoch);
            Assert.Equal(row.Level, site.Level);
            Assert.True(site.AtSite(floor, floor.Y));
            Assert.False(site.AtSite(row.Position, floor.Y));
            Assert.False(site.AtSite(floor + (site.Within + .25f) * Vector3.UnitX, floor.Y));
        }
    }

    [Fact]
    public void TheThirdMissAtTheSameSiteAcceptsOnlyTravelReachOnTheRightFloor()
    {
        var q = Shadow();
        var m = new StepMemory();
        var floor = Ranges[0].Position + 4.5f * Vector3.UnitY;
        var here = Journal(q, floor);
        var site = StepRules.Decide(q, here, m, DateTime.UnixEpoch);
        var edge = Journal(q, floor + (site.Within + .25f) * Vector3.UnitX);
        var far = Journal(q, floor + (site.Within + .6f) * Vector3.UnitX);
        var wrongFloor = Journal(q, Ranges[0].Position);
        var other = StepRules.Decide(q, Journal(q, Ranges[1].Position), m, DateTime.UnixEpoch);
        Assert.Equal(SiteArrival.Retry, m.CheckSite(other, far, Ranges[1].Position.Y));
        Assert.Equal(SiteArrival.Retry, m.CheckSite(site, edge, floor.Y));
        Assert.Equal(SiteArrival.Retry, m.CheckSite(site, edge, floor.Y));
        Assert.Equal(SiteArrival.Arrived, m.CheckSite(site, edge, floor.Y));
        Assert.Equal(SiteArrival.Retry, m.CheckSite(site, far, floor.Y));
        Assert.Equal(SiteArrival.Arrived, m.CheckSite(site, here, floor.Y));
        Assert.Equal(SiteArrival.Retry, m.CheckSite(site, far, floor.Y));
        Assert.Equal(SiteArrival.Retry, m.CheckSite(site, far, floor.Y));
        Assert.Equal(SiteArrival.Ask, m.CheckSite(site, far, floor.Y));
        Assert.Equal(SiteArrival.Retry, m.CheckSite(site, wrongFloor, floor.Y));
        Assert.Equal(SiteArrival.Retry, m.CheckSite(site, wrongFloor, floor.Y));
        Assert.Equal(SiteArrival.Ask, m.CheckSite(site, wrongFloor, floor.Y));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SwimmingBesideTheIslandGoesAshoreBeforeLookingForAnUnfinishedTrigger(bool missingFerry)
    {
        var q = Shadow(missingFerry: missingFerry);
        var m = new StepMemory();
        var swimming = new StepSnapshot
        {
            Quest = Moon, Accepted = true, Sequence = 1, Fighter = true, Swimming = true,
            Territory = Zone, Player = Ranges[0].Position - 8 * Vector3.UnitX,
            Variables = [0, 0, 0, 0, 0, 0x80],
        };
        var trip = StepRules.Decide(q, swimming, m, DateTime.UnixEpoch);
        Assert.Equal(StepKind.Go, trip.Kind);
        Assert.True(trip.Ashore);
        Assert.Equal(0u, trip.Level);
        Assert.Equal(Ranges[0].Position, trip.Spot);
        Assert.False(trip.ExactSite);
        Assert.False(trip.OnFoot);
        Assert.False(StepRules.AwaitSpawn(q, 1, trip));
        Assert.False(q.Sahagin!.TryAnotherSite(q, trip, swimming, m, new("No way there", MapAnswer: true)));
        var next = StepRules.Decide(q, Journal(q, Ranges[0].Position, 0x80), m, DateTime.UnixEpoch);
        Assert.True(next.ExactSite);
        Assert.True(next.OnFoot);
        Assert.Equal(Ranges[1].Level, next.Level);
        Assert.Empty(m.Looked);
        Assert.Empty(m.RefusedSites);
    }

    [Fact]
    public void TheShoreApproachUsesTheNearestDryFloorAndKeepsGoingIfStillSwimmingAtTheEdge()
    {
        var land = Ranges[0].Position;
        var edge = land - 4 * Vector3.UnitX;
        var water = edge with { Y = -42.2f };
        var swimmer = water - 10 * Vector3.UnitX;
        var floors = ShoreFloors(water, edge, land);
        Assert.Equal(edge, SahaginSearch.ShoreGoal(swimmer, land, floors));
        Assert.Equal(land, SahaginSearch.ShoreGoal(water, land, floors));
        Assert.Equal(land, SahaginSearch.ShoreGoal(swimmer, land, ShoreFloors()));
        var inland = edge + 3 * Vector3.UnitX;
        Assert.Equal(inland, SahaginSearch.ShoreGoal(water, land, ShoreFloors(water, edge, inland, land)));
    }

    [Fact]
    public void TheShoreSearchCanSeeDryGroundAboveTheBeachBand()
    {
        var swimmer = new Vector3(0, -42.2f, 0);
        var bank = new Vector3(5, -37.5f, 0);
        var land = new Vector3(24, -40, 0);
        Assert.Equal(bank, SahaginSearch.ShoreGoal(swimmer, land, ShoreFloors(swimmer, bank)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALocalShoreCanBeReadyWhenTheWideBoxIsPendingOrOnlyFindsWater(bool pending)
    {
        var swimmer = new Vector3(0, -42.2f, 0);
        var edge = new Vector3(4, -41, 0);
        var land = new Vector3(32, -40, 0);
        var log = new List<string>();
        var shore = SahaginSearch.ShoreGoal(swimmer, land, (_, across, _) => across <= 12
            ? new(NavStatus.Ready, edge)
            : pending ? new(NavStatus.NotReady, null) : new(NavStatus.Ready, swimmer), log.Add);
        Assert.Equal(edge, shore);
        Assert.Empty(log);
    }

    [Fact]
    public void TheShoreFallbackExplainsWhyNeitherBoxFoundLand()
    {
        var swimmer = new Vector3(0, -42.2f, 0);
        var land = new Vector3(32, -40, 0);
        var log = new List<string>();
        var shore = SahaginSearch.ShoreGoal(swimmer, land, (_, across, _) => across <= 12
            ? new(NavStatus.Ready, swimmer) : new(NavStatus.NotReady, null), log.Add);
        Assert.Equal(land, shore);
        var reason = Assert.Single(log);
        Assert.Contains("not ready", reason);
        Assert.Contains("water", reason);
    }

    [Fact]
    public void ASwimmerAlreadyInsideTravelRangeOfTheNearestTriggerStillMoves()
    {
        var q = Shadow();
        var swimming = new StepSnapshot
        {
            Quest = Moon, Accepted = true, Sequence = 1, Fighter = true, Swimming = true,
            Territory = Zone, Player = Ranges[0].Position - Vector3.UnitX - Vector3.UnitY,
        };
        var shore = StepRules.Decide(q, swimming, new StepMemory(), DateTime.UnixEpoch);
        var goal = SahaginSearch.ShoreGoal(swimming.Player, shore.Spot!.Value, ShoreFloors(Ranges[0].Position, Ranges[1].Position));
        Assert.False(StepPlan.WithinTravelRange(swimming.Player, goal, shore.Within, shore.Kind, exactTarget: true));
    }

    [Fact]
    public void TheShoreApproachStopsAfterThreeWetArrivalsAndNeverCountsOneAsAVisit()
    {
        var q = Shadow();
        var m = new StepMemory();
        var swimming = new StepSnapshot
        {
            Quest = Moon, Accepted = true, Sequence = 1, Fighter = true, Swimming = true,
            Territory = Zone, Player = Ranges[0].Position,
        };
        var shore = StepRules.Decide(q, swimming, m, DateTime.UnixEpoch);
        Assert.False(shore.ReachedShore(swimming));
        Assert.Equal(SiteArrival.Retry, m.CheckSite(shore, swimming, swimming.Player.Y));
        Assert.Equal(SiteArrival.Retry, m.CheckSite(shore, swimming, swimming.Player.Y));
        Assert.Equal(SiteArrival.Ask, m.CheckSite(shore, swimming, swimming.Player.Y));
        var dry = Journal(q, Ranges[1].Position);
        Assert.True(shore.ReachedShore(dry));
        Assert.False(shore.ReachedShore(new StepSnapshot { Territory = 129 }));
        Assert.Equal(SiteArrival.Arrived, m.CheckSite(shore, dry, dry.Player.Y));
        var site = StepRules.Decide(q, Journal(q, swimming.Player), m, DateTime.UnixEpoch);
        Assert.Equal(SiteArrival.Retry, m.CheckSite(site, swimming, swimming.Player.Y));
        Assert.Empty(m.Looked);
    }

    [Fact]
    public void AlternatingShoreAndSiteMissesStillStopsOnTheThirdOfEach()
    {
        var q = Shadow();
        var m = new StepMemory();
        var wet = new StepSnapshot
        {
            Quest = Moon, Accepted = true, Sequence = 1, Fighter = true, Swimming = true,
            Territory = Zone, Player = Ranges[0].Position,
        };
        var dry = Journal(q, wet.Player);
        var site = StepRules.Decide(q, dry, m, DateTime.UnixEpoch);
        var shore = StepRules.Decide(q, wet, m, DateTime.UnixEpoch);
        var busy = new StepPlan(StepKind.Wait, "busy");
        for (var attempt = 1; attempt <= 3; ++attempt)
        {
            var expected = attempt == 3 ? SiteArrival.Ask : SiteArrival.Retry;
            m.ResetSiteRetries(site);
            Assert.Equal(expected, m.CheckSite(site, wet));
            m.ResetSiteRetries(busy);
            m.ResetSiteRetries(shore);
            Assert.Equal(expected, m.CheckSite(shore, wet));
        }

        Assert.Equal(SiteArrival.Retry, m.CheckSite(site, wet));
        Assert.Equal(SiteArrival.Arrived, m.CheckSite(shore, dry));
        Assert.Equal(SiteArrival.Retry, m.CheckSite(site, wet));
        Assert.Equal(SiteArrival.Arrived, m.CheckSite(shore, dry));
        Assert.Equal(SiteArrival.Ask, m.CheckSite(site, wet));
    }

    [Fact]
    public void TheFerryComesFirstOnlyOnTheMainland()
    {
        var q = Shadow();
        var m = new StepMemory();
        var plan = StepRules.Decide(q, Journal(q, Aleport, 0x20), m, DateTime.UnixEpoch);
        Assert.Equal(Ferry.Level, plan.Level);
        Assert.False(plan.ExactSite);
        Assert.False(plan.OnFoot);
        var boat = new StepObject(1, Ferry.Object, StepObjectKind.Npc, "Pahh", Ferry.Position, 71026, true, true);
        var here = StepRules.Decide(q, Journal(q, Ferry.Position, 0x20, boat), m, DateTime.UnixEpoch);
        Assert.Equal(StepKind.Talk, here.Kind);
        Assert.Same(boat, here.Target);
        var there = StepRules.Decide(q, Journal(q, new(-815.47375f, -42.068264f, 690.426f), 0x20), m, DateTime.UnixEpoch);
        Assert.Equal(StepKind.Go, there.Kind);
        Assert.Contains(Ranges, r => r.Level == there.Level);
        Assert.True(there.OnFoot);
    }

    [Theory]
    [InlineData(true)] // the tamer, before the crossing
    [InlineData(false)] // a sentry, with every place looked at
    public void SomeoneOutOfReachIsNamedAsTheReasonInsteadOfMissingEnemies(bool ferry)
    {
        var q = ferry ? Shadow() : Salvation();
        var who = ferry ? new StepObject(1, Ferry.Object, StepObjectKind.Npc, "Pahh", Ferry.Position, 71026, true, true)
            : new StepObject(1, 1008816, StepObjectKind.Npc, "Sahagin sentry", Sentries[0].Position, 71026, true, true);
        var m = new StepMemory();
        m.Looked.UnionWith(ferry ? [Ferry.Level] : Sentries.Select(p => p.Level));
        m.Tried.Add(who.Key);
        var s = Journal(q, who.Position, 0, who);
        Assert.StartsWith("Couldn't find the quest's enemies", StepRules.Decide(q, s, m, DateTime.UnixEpoch).What);
        m.Unreached[who.Key] = "No way there.";
        var plan = StepRules.Decide(q, s, m, DateTime.UnixEpoch);
        Assert.Equal(StepKind.AskUser, plan.Kind);
        Assert.StartsWith($"Couldn't reach {who.Name}: No way there.", plan.What);
    }

    [Fact]
    public void AGapInTheRangeTableDoesNotShiftTheJournalBitsOrSendUsBackToTheFerry()
    {
        var q = Shadow(missing: Ranges[1].Level);
        var s = Journal(q, Ranges[2].Position, 0xA0);
        var m = new StepMemory();
        for (var i = 0; i < 3; ++i)
        {
            var plan = StepRules.Decide(q, s, m, DateTime.UnixEpoch);
            Assert.Equal(StepKind.Go, plan.Kind);
            Assert.True(m.Looked.Add(plan.Level));
        }
        Assert.Equal(Ranges[3..].Select(p => p.Level), m.Looked.Order());
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, s, m, DateTime.UnixEpoch).Kind);
    }

    [Fact]
    public void TheFirstJournalFlagCanArriveBeforeTheEnemyButTheFerryAndLaterStepsDoNotWait()
    {
        var q = Shadow();
        var site = StepRules.Decide(q, Journal(q, Ranges[0].Position), new StepMemory(), DateTime.UnixEpoch);
        Assert.True(StepRules.AwaitSpawn(q, 1, site));
        Assert.False(StepRules.AwaitSpawn(q, 255, site));
        var crossing = StepRules.Decide(q, Journal(q, Aleport), new StepMemory(), DateTime.UnixEpoch);
        Assert.False(StepRules.AwaitSpawn(q, 1, crossing));

        var keys = Salvation();
        var sentry = new StepObject(1, 1008816, StepObjectKind.Npc, "Sahagin sentry", Sentries[0].Position, 71026, true, true);
        var talk = StepRules.Decide(keys, Journal(keys, sentry.Position, 0, sentry), new StepMemory(), DateTime.UnixEpoch);
        Assert.True(StepRules.AwaitSpawn(keys, 1, talk));
        Assert.False(StepRules.AwaitSpawn(keys, 2, talk));
        Assert.False(StepRules.AwaitSpawn(keys, 1, null));
    }

    [Fact]
    public void AnUnreachableSiteCanBeSkippedOnceButAPlayerStopOrFerryFailureCannot()
    {
        var q = Shadow();
        var s = Journal(q, Ranges[0].Position, 0x3C);
        var m = new StepMemory();
        var first = StepRules.Decide(q, s, m, DateTime.UnixEpoch);
        var ferry = StepRules.Decide(q, Journal(q, Aleport), m, DateTime.UnixEpoch);
        var blocked = new NavFailure("No way there", MapAnswer: true);
        var search = q.Sahagin!;
        Assert.False(search.TryAnotherSite(q, first, s, m, blocked with { ByPlayer = true }));
        Assert.False(search.TryAnotherSite(q, first, s, m, blocked with { Retryable = true }));
        Assert.False(search.TryAnotherSite(q, first, s, m, blocked with { FlightOnlyRefusal = true }));
        Assert.False(search.TryAnotherSite(q, first, s, m, blocked with { LandingRefused = true }));
        Assert.False(search.TryAnotherSite(q, first, s, m, blocked with { TakeOffRefused = true }));
        Assert.False(search.TryAnotherSite(q, first, s, m, blocked with { MapAnswer = false }));
        Assert.False(search.TryAnotherSite(q, first, s, m, null));
        Assert.False(search.TryAnotherSite(q, ferry, s, m, blocked));
        Assert.Empty(m.Looked);
        Assert.Empty(m.RefusedSites);
        Assert.True(search.TryAnotherSite(q, first, s, m, blocked));
        Assert.False(search.TryAnotherSite(q, first, s, m, blocked));
        var last = StepRules.Decide(q, s, m, DateTime.UnixEpoch);
        Assert.Equal(Ranges[1].Level, last.Level);
        Assert.False(search.TryAnotherSite(q, last, s, m, blocked));
        Assert.Equal(first.Level, Assert.Single(m.RefusedSites));
        Assert.DoesNotContain(last.Level, m.Looked);
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, s, m, DateTime.UnixEpoch).Kind);
    }

    [Fact]
    public void AFinalGroundRefusalAfterRecoveryAtAleportMovesOnToAnotherSentry()
    {
        var q = Salvation();
        var m = new StepMemory();
        var first = StepRules.Decide(q, Journal(q, Sentries[3].Position), m, DateTime.UnixEpoch);
        var refused = new NavFailure("No way there", MapAnswer: true);
        Assert.Equal(NavEndStep.TeleportAndAskAgain, NavEndRule.After(refused, false, true, false, false));
        var recovered = Journal(q, Aleport);
        Assert.Equal(NavEndStep.GiveUp, NavEndRule.After(refused, false, false, false, false));
        Assert.True(q.Sahagin!.TryAnotherSite(q, first, recovered, m, refused));
        var next = StepRules.Decide(q, recovered, m, DateTime.UnixEpoch);
        Assert.True(next.ExactSite);
        Assert.NotEqual(first.Level, next.Level);
    }

    [Fact]
    public void TheNextDailyCanStillTeleportOffMoonshadeIsleWithoutFlight()
    {
        var q = Salvation();
        var island = Journal(q, new(-815.47375f, -42.068264f, 690.426f));
        var plan = StepRules.Decide(q, island, new StepMemory(), DateTime.UnixEpoch);
        Assert.False(plan.OnFoot);
        Assert.False(q.Sahagin!.LocalSearch(plan, island));
        Assert.True(q.Sahagin.LocalSearch(plan, Journal(q, Sentries[0].Position)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ABlockedSentryIsSkippedAsBothAnNpcAndASearchSite(bool appearedAfterLooking)
    {
        var q = Salvation();
        var a = new StepObject(1, 1008816, StepObjectKind.Npc, "Sahagin sentry", Sentries[0].Position, 71026, true, true);
        var b = a with { Id = 2, BaseId = 1008817, Position = Sentries[1].Position };
        var s = Journal(q, a.Position, 0, a, b);
        var m = new StepMemory();
        if (appearedAfterLooking) m.Looked.Add(Sentries[0].Level);
        var talk = StepRules.Decide(q, s, m, DateTime.UnixEpoch);
        Assert.Same(a, talk.Target);
        Assert.True(q.Sahagin!.LocalSearch(talk, s));
        Assert.True(q.Sahagin.TryAnotherSite(q, talk, s, m, new NavFailure("No way there", MapAnswer: true)));
        Assert.Contains(a.Key, m.Tried);
        Assert.Contains(Sentries[0].Level, m.Looked);
        Assert.Same(b, StepRules.Decide(q, s, m, DateTime.UnixEpoch).Target);
        var look = StepRules.Decide(q, Journal(q, a.Position), m, DateTime.UnixEpoch);
        Assert.NotEqual(Sentries[0].Level, look.Level);
    }

    [Theory]
    [InlineData(0f, true)]
    [InlineData(4.5f, true)]
    [InlineData(0f, false)]
    public void WalkingToTheLastRefusedTriggerResumesTheSearchThereOnce(float floorOffset, bool seen)
    {
        var q = Shadow();
        var m = new StepMemory();
        var spot = Ranges[0].Position;
        var floor = spot + Vector3.UnitY * floorOffset;
        var away = Journal(q, spot + Vector3.UnitX * 10, 0x7C);
        var last = StepRules.Decide(q, away, m, DateTime.UnixEpoch);
        Assert.False(q.Sahagin!.TryAnotherSite(q, last, away, m, new("No way there", MapAnswer: true), floor.Y));
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, away, m, DateTime.UnixEpoch).Kind);
        var above = Journal(q, floor + Vector3.UnitY * 4, 0x7C);
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, above, m, DateTime.UnixEpoch).Kind);

        var here = Journal(q, floor, 0x7C);
        m.Observe(here.Signature(), DateTime.UnixEpoch);
        var resumed = StepRules.Decide(q, here, m, DateTime.UnixEpoch);
        Assert.Equal(StepKind.Go, resumed.Kind);
        Assert.Equal(last.Level, resumed.Level);
        Assert.True(resumed.AtSite(here.Player));
        Assert.True(StepRules.AwaitSpawn(q, 1, resumed));
        m.FinishLook(resumed, seen, spawnWaited: true);
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, here, m, DateTime.UnixEpoch).Kind);
        for (byte change = 1; change <= 3; ++change)
        {
            here.Variables[0] = change;
            var now = DateTime.UnixEpoch.AddSeconds(5 * change);
            Assert.True(m.Observe(here.Signature(), now));
            Assert.Equal(StepKind.AskUser, StepRules.Decide(q, here, m, now).Kind);
        }
        Assert.Null(m.ResumeSite);
    }

    [Fact]
    public void TheResumedTriggerGetsItsOneSpawnWaitEvenIfTheEnemyRowsAreMissing()
    {
        var full = Shadow();
        var q = new QuestScript { Quest = Moon, Giver = full.Giver, Todos = full.Todos, Sahagin = full.Sahagin };
        var m = new StepMemory();
        var here = Journal(q, Ranges[0].Position, 0x7C);
        var last = StepRules.Decide(q, here, m, DateTime.UnixEpoch);
        Assert.False(q.Sahagin!.TryAnotherSite(q, last, here, m, new("No way there", MapAnswer: true)));
        var resumed = StepRules.Decide(q, here, m, DateTime.UnixEpoch);
        Assert.Equal(last.Level, resumed.Level);
        var wait = StepRules.StartSpawnWait(q, here, resumed);
        Assert.True(wait);
        m.FinishLook(resumed, seen: true, spawnWaited: wait);
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, here, m, DateTime.UnixEpoch.AddSeconds(5)).Kind);
    }

    [Fact]
    public void ALookOnANonFighterBeforeTheSpawnWaitDoesNotSpendTheManualTrigger()
    {
        var q = Shadow();
        var m = new StepMemory();
        var here = Journal(q, Ranges[0].Position, 0x7C);
        var last = StepRules.Decide(q, here, m, DateTime.UnixEpoch);
        Assert.False(q.Sahagin!.TryAnotherSite(q, last, here, m, new("No way there", MapAnswer: true)));
        var attacked = new StepSnapshot
        {
            Quest = Moon, Accepted = true, Sequence = 1, AcceptJob = 31, Job = 16, InCombat = true,
            ScriptRead = false, Territory = Zone, Player = here.Player, Variables = here.Variables,
        };
        var look = StepRules.Decide(q, attacked, m, DateTime.UnixEpoch);
        Assert.Equal(last.Level, look.Level);
        Assert.False(StepRules.StartSpawnWait(q, attacked, look));
        m.FinishLook(look, seen: false, spawnWaited: false);
        var resumed = StepRules.Decide(q, here, m, DateTime.UnixEpoch.AddSeconds(5));
        Assert.Equal(last.Level, resumed.Level);
        Assert.True(StepRules.AwaitSpawn(q, 1, resumed));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AManualWalkCanRevealTheFloorMissingDuringTheFailedTrip(bool tilesPendingAtResume)
    {
        var q = Shadow();
        var m = new StepMemory();
        var row = Ranges[0].Position;
        var away = Journal(q, row + Vector3.UnitX * 10, 0x7C);
        var last = StepRules.Decide(q, away, m, DateTime.UnixEpoch);
        Assert.False(q.Sahagin!.TryAnotherSite(q, last, away, m, new("No way there", MapAnswer: true), row.Y));
        var floor = row + Vector3.UnitY * 4.5f;
        var mesh = NavTestFiles.FloorPcb(row.X - 8, row.Z - 8, row.X + 8, row.Z + 8, floor.Y);
        using var maps = new NavMaps(new MapEnvironment { Files = _ => mesh }) { Enabled = true };
        if (tilesPendingAtResume)
        {
            Assert.Equal(NavStatus.NotReady, maps.Nearest(row, 1, 6).Status);
            SahaginSearch.RefreshResumeFloor(m, maps);
            Assert.Null(m.ResumeFloor);
            var earlyBit = Journal(q, floor, 0xFC);
            Assert.Equal(StepKind.Wait, StepRules.Decide(q, earlyBit, m, DateTime.UnixEpoch).Kind);
        }
        maps.Enter(new ZoneLayout
        {
            Territory = Zone, Pieces = [new(PieceShape.Mesh, "island.pcb", Matrix4x4.Identity, 0, 0, ColliderOrigin.Terrain, 1)],
        }, floor);
        Assert.True(maps.WaitSettled(TimeSpan.FromSeconds(10)));
        SahaginSearch.RefreshResumeFloor(m, maps, retry: tilesPendingAtResume);
        var resumed = StepRules.Decide(q, Journal(q, floor, tilesPendingAtResume ? (byte)0xFC : (byte)0x7C), m, DateTime.UnixEpoch);
        Assert.Equal(last.Level, resumed.Level);
        Assert.True(resumed.AtSite(floor));
    }

    [Fact]
    public void TheManualTriggerDoesNotWaitForeverForMissingTiles()
    {
        var q = Shadow();
        var m = new StepMemory();
        var here = Journal(q, Ranges[0].Position, 0x7C);
        var last = StepRules.Decide(q, here, m, DateTime.UnixEpoch);
        Assert.False(q.Sahagin!.TryAnotherSite(q, last, here, m, new("No way there", MapAnswer: true)));
        using var maps = new NavMaps(new MapEnvironment { Files = _ => null }) { Enabled = true };
        SahaginSearch.RefreshResumeFloor(m, maps);
        for (var i = 0; i < 3; ++i)
        {
            Assert.Equal(StepKind.Wait, StepRules.Decide(q, here, m, DateTime.UnixEpoch.AddSeconds(i)).Kind);
            SahaginSearch.RefreshResumeFloor(m, maps, retry: true);
        }
        Assert.Equal(last.Level, StepRules.Decide(q, here, m, DateTime.UnixEpoch.AddSeconds(3)).Level);
        Assert.Null(m.ResumeFloor);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheJournalCanSetTheLastTriggerBitBeforeThePlayerResumesAndTheEnemyAppears(bool checkedAnotherSite)
    {
        var q = Shadow();
        var m = new StepMemory();
        m.RefusedSites.Add(Ranges[5].Level);
        if (checkedAnotherSite) m.Looked.Add(Ranges[4].Level);
        else m.RefusedSites.Add(Ranges[4].Level);
        var spot = Ranges[0].Position;
        var away = Journal(q, spot + Vector3.UnitX * 10, 0x70);
        m.Observe(away.Signature(), DateTime.UnixEpoch);
        var last = StepRules.Decide(q, away, m, DateTime.UnixEpoch);
        Assert.False(q.Sahagin!.TryAnotherSite(q, last, away, m, new("No way there", MapAnswer: true)));
        var here = Journal(q, spot, 0xF0);
        Assert.True(m.Observe(here.Signature(), DateTime.UnixEpoch.AddSeconds(5)));
        var resting = new StepSnapshot
        {
            Quest = Moon, Accepted = true, Sequence = 1, Fighter = true, Hp = 50,
            Territory = Zone, Player = spot, Variables = here.Variables,
        };
        Assert.Equal(StepKind.Wait, StepRules.Decide(q, resting, m, DateTime.UnixEpoch.AddSeconds(5)).Kind);
        var resumed = StepRules.Decide(q, here, m, DateTime.UnixEpoch.AddSeconds(6));
        Assert.Equal(last.Level, resumed.Level);
        Assert.True(StepRules.AwaitSpawn(q, 1, resumed));
        Assert.Null(m.ResumeSite);
        m.FinishLook(resumed, seen: true, spawnWaited: true);
        var after = StepRules.Decide(q, here, m, DateTime.UnixEpoch.AddSeconds(10));
        if (checkedAnotherSite) Assert.Equal(Ranges[4].Level, after.Level);
        else Assert.Equal(StepKind.AskUser, after.Kind);
    }

    [Fact]
    public void WhenNoAlternativeRemainsThePlayerCanWalkToTheLastSentryAndResume()
    {
        var q = Salvation();
        var m = new StepMemory();
        var s = Journal(q, Aleport, 0x7E);
        m.Observe(s.Signature(), DateTime.UnixEpoch);
        var last = StepRules.Decide(q, s, m, DateTime.UnixEpoch);
        Assert.False(q.Sahagin!.TryAnotherSite(q, last, s, m, new("No way there", MapAnswer: true)));
        Assert.Empty(m.RefusedSites);
        Assert.Empty(m.Looked);
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, s, m, DateTime.UnixEpoch).Kind);
        var npc = new StepObject(1, 1008816, StepObjectKind.Npc, "Sahagin sentry", Sentries[0].Position, 71026, true, true);
        var nearby = Journal(q, npc.Position + Vector3.UnitX * 10, 0x7E, npc);
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, nearby, m, DateTime.UnixEpoch).Kind);
        var resumed = Journal(q, npc.Position, 0x7E, npc);
        var talk = StepRules.Decide(q, resumed, m, DateTime.UnixEpoch);
        Assert.Same(npc, talk.Target);
        var tries = new TalkTries();
        var now = DateTime.UnixEpoch;
        Assert.Equal(TalkMove.Click, tries.Next(now, npc.Id, resumed.Player, stepRunning: false, mayStep: talk.MayStepCloser).Move);
        tries.Clicked(now, npc.Id, resumed.Player);
        tries.Seen(now.AddSeconds(.1), TalkTries.TooFar);
        Assert.Equal(TalkMove.GiveUp, tries.Next(now.AddSeconds(1.5), npc.Id, resumed.Player, stepRunning: false, mayStep: talk.MayStepCloser).Move);
    }

    [Fact]
    public void ProgressReopensEmptySitesButNotARefusedSiteOrItsNewlyMarkedSentry()
    {
        var q = Salvation();
        var m = new StepMemory();
        var start = Journal(q, Sentries[0].Position);
        m.Observe(start.Signature(), DateTime.UnixEpoch);
        var first = StepRules.Decide(q, start, m, DateTime.UnixEpoch);
        Assert.True(q.Sahagin!.TryAnotherSite(q, first, start, m, new("No way there", MapAnswer: true)));
        m.Looked.Add(Sentries[1].Level);

        var marked = new StepObject(5, 1008816, StepObjectKind.Npc, "Sahagin sentry", Sentries[0].Position, 71026, true, true);
        var later = Journal(q, marked.Position, 0x20, marked);
        Assert.True(m.Observe(later.Signature(), DateTime.UnixEpoch.AddSeconds(5)));
        var next = StepRules.Decide(q, later, m, DateTime.UnixEpoch.AddSeconds(6));
        Assert.Equal(StepKind.Go, next.Kind);
        Assert.Equal(Sentries[1].Level, next.Level);
    }

    [Fact]
    public void ASecondRefusalAfterAnotherSentryAppearsDoesNotReopenTheFirst()
    {
        var q = Salvation();
        var m = new StepMemory();
        m.Looked.Add(Sentries[1].Level);
        var before = Journal(q, Aleport, 0x3E);
        var first = StepRules.Decide(q, before, m, DateTime.UnixEpoch);
        var refusal = new NavFailure("No way there", MapAnswer: true);
        Assert.False(q.Sahagin!.TryAnotherSite(q, first, before, m, refusal));
        Assert.Empty(m.RefusedSites);

        var npc = new StepObject(2, 1008817, StepObjectKind.Npc, "Sahagin sentry", Sentries[1].Position, 71026, true, true);
        var later = Journal(q, Aleport, 0x3E, npc);
        var talk = StepRules.Decide(q, later, m, DateTime.UnixEpoch);
        Assert.Same(npc, talk.Target);
        Assert.False(q.Sahagin.TryAnotherSite(q, talk, later, m, refusal));
        Assert.Equal(first.Level, Assert.Single(m.RefusedSites));
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, later, m, DateTime.UnixEpoch).Kind);
    }

    [Fact]
    public void ANewlyVisibleSentryIsAnotherOptionEvenWhenEveryOtherSiteHasBeenChecked()
    {
        var q = Salvation();
        var m = new StepMemory();
        foreach (var site in Sentries[1..]) m.Looked.Add(site.Level);
        var first = StepRules.Decide(q, Journal(q, Sentries[0].Position), m, DateTime.UnixEpoch);
        var sentry = new StepObject(2, 1008817, StepObjectKind.Npc, "Sahagin sentry", Sentries[1].Position, 71026, true, true);
        var refusal = new NavFailure("No way there", MapAnswer: true);
        var s = Journal(q, Sentries[0].Position, 0, sentry);
        m.Tried.Add(sentry.Key);
        Assert.False(q.Sahagin!.TryAnotherSite(q, first, s, m, refusal));
        m.Tried.Clear();
        Assert.True(q.Sahagin.TryAnotherSite(q, first, s, m, refusal));
        Assert.Same(sentry, StepRules.Decide(q, s, m, DateTime.UnixEpoch).Target);
    }

    [Fact]
    public void TheNextTripWithoutAMapAnswerKeepsItsSite()
    {
        var q = Salvation();
        var s = Journal(q, Sentries[0].Position);
        var m = new StepMemory();
        var first = StepRules.Decide(q, s, m, DateTime.UnixEpoch);
        var search = q.Sahagin!;
        Assert.True(search.TryAnotherSite(q, first, s, m, new NavFailure("No way there", MapAnswer: true)));
        var second = StepRules.Decide(q, s, m, DateTime.UnixEpoch);
        Assert.False(search.TryAnotherSite(q, second, s, m, null));
        Assert.DoesNotContain(second.Level, m.Looked);
    }
}
