using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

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
        foreach (var q in new[] { Salvation(missingSites: true), Shadow(missingSites: true), Shadow(missingFerry: true) })
        {
            var s = new StepSnapshot
            {
                Quest = q.Quest, Accepted = true, Sequence = 1, AcceptJob = 31, Job = 16, Fighter = false,
                Territory = Zone, Player = West.Position, Swimming = true, InCombat = true, ScriptRead = remembered, Remembered = remembered,
                Markers = Journal(q, West.Position).Markers,
            };
            var step = StepRules.Decide(q, s, new StepMemory(), DateTime.UnixEpoch);
            Assert.DoesNotContain(s.Markers, marker => marker.IsArea && marker.Position == step.Spot);
            if (q.Quest == Moon) Assert.Equal(Ferry.Level, step.Level);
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
    public void TheFloorOfAnOpenAirSiteIsAboveTheSubmergedLayerEvenWhenTheRowIsCloserToWater()
    {
        var spot = Sentries[3].Position;
        var land = spot with { Y = -38.58f };
        var water = spot with { Y = -42.20f };
        Vector3? Nearest(Vector3 point, float across, float rise) => new[] { water, land }
            .Where(p => Math.Abs(point.Y - p.Y) <= rise).MinBy(p => Vector3.DistanceSquared(p, point));
        Assert.Equal(land.Y, SahaginSearch.FloorHeight(spot - 5f * Vector3.UnitY, Nearest));
        Assert.Equal(land.Y, SahaginSearch.FloorHeight(spot + 5f * Vector3.UnitY, Nearest));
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

    [Fact]
    public void SwimmingBesideTheIslandDoesNotStartAWalkToATrigger()
    {
        var q = Shadow();
        var swimming = new StepSnapshot
        {
            Quest = Moon, Accepted = true, Sequence = 1, Fighter = true, Swimming = true,
            Territory = Zone, Player = Ranges[0].Position,
        };
        var trip = StepRules.Decide(q, swimming, new StepMemory(), DateTime.UnixEpoch);
        Assert.Equal(Ferry.Level, trip.Level);
        Assert.False(trip.OnFoot);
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

    [Fact]
    public void WhenNoAlternativeRemainsThePlayerCanWalkToTheLastSentryAndResume()
    {
        var q = Salvation();
        var m = new StepMemory();
        var s = Journal(q, Aleport, 0x7E);
        m.Observe(s.Signature(), DateTime.UnixEpoch);
        var last = StepRules.Decide(q, s, m, DateTime.UnixEpoch);
        Assert.False(q.Sahagin!.TryAnotherSite(q, last, s, m, new("No way there", MapAnswer: true)));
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
