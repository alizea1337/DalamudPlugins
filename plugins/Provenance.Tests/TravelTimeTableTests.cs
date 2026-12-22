using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The shipped travel-time table (<see cref="TravelTimeTable"/>): built by the lab tool from a zone's whole ground map, one flood per
/// aetheryte (<see cref="TravelTimeGrid"/>); written and read back unchanged; looked up at and between its cells; and the teleport
/// choice's second source, after the zone's saved map and before the straight line, a zone it lacks falling back to the straight line.
/// </summary>
public class TravelTimeTableTests
{
    private static GroundMap Build(ZoneScene scene)
    {
        var settings = GroundSettings.Game;
        var ground = new GroundMap(settings);
        var builder = new GroundTileBuilder(settings);
        foreach (var tile in GroundTileBuilder.TilesToBuild(scene, settings)) ground.Add(builder.Build(scene, tile));
        return ground;
    }

    /// <summary>
    /// Open ground 240 yalms square with a wall across most of it at x 0 (from the south edge to z 100): an aetheryte west of the wall in
    /// the south; the ground east of the wall in the south is reached only round the wall's north end.
    /// </summary>
    private static ZoneScene Walled() => new ZoneScene.Builder()
        .Floor(-120, -120, 120, 120, 0)
        .Block(new Vector3(-1, 0, -120), new Vector3(1, 8, 100))
        .Build();

    private static readonly Vector3 Aetheryte = new(-40, 0, -80);

    [Fact]
    public void TheGridHoldsTheWayRoundAWallOnTheGroundAndTheStraightFlightWithFlying()
    {
        using var ground = Build(Walled());
        var grid = TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: true)!;
        Assert.NotNull(grid);
        var behind = new Vector3(40, 0, -80);
        var walked = grid.Seconds(7, behind, flying: false)!.Value;
        var flown = grid.Seconds(7, behind, flying: true)!.Value;
        // On the ground: round the wall's end (about 2 x 180 + 80 yalms), ridden. Within a cell's ride of the planner's own estimate.
        var round = Vector2.Distance(new(-40, -80), new(0, 101)) + Vector2.Distance(new(0, 101), new(40, -80));
        var expected = TravelTimes.Straight(round, TripTimeModel.Starting, mayFly: false);
        Assert.InRange(walked, expected - 1, expected + TravelTimeGrid.CellSize / TripTimeModel.StartingRideSpeed + 1);
        // With flying: the straight flight of 80 yalms, mounting, the take-off and the landing.
        var flight = TravelTimes.Straight(80, TripTimeModel.Starting, mayFly: true);
        Assert.InRange(flown, flight - 1, flight + 2);
        // Beside the aetheryte: a short run (no mount), the same either way.
        var near = Aetheryte + new Vector3(10, 0, 0);
        Assert.InRange(grid.Seconds(7, near, flying: false)!.Value, 0, 4);
        Assert.Equal(grid.Seconds(7, near, flying: false), grid.Seconds(7, near, flying: true));
        // Off the ground (outside the grid) and an aetheryte the zone hasn't: nothing.
        Assert.Null(grid.Seconds(7, new Vector3(500, 0, 0), flying: false));
        Assert.Null(grid.Seconds(8, behind, flying: false));
    }

    [Fact]
    public void ACellTakesItsTimeOnlyFromPolygonsReallyInItFromTheirNearestPoint()
    {
        // A triangle of ground (a diagonal edge from (40, 0) to (0, 40)) over cells of 16 yalms: its bounds cover the far corner cell,
        // the triangle doesn't (a wall's other side would get its time). A cell it reaches is timed from its point nearest the middle.
        var triangle = new FloodPolygon(0, Vector3.Zero, Vector2.Zero, new Vector2(40, 40), [Vector2.Zero, new Vector2(40, 0), new Vector2(0, 40)]);
        var cells = new TravelTimeGrid.Grid(Vector2.Zero, 16, 3, 3).Fill([triangle], (_, point) => Vector2.Distance(Vector2.Zero, point) / 10);
        Assert.Equal(ZoneTimeGrid.None, cells[2 * 3 + 2]);
        Assert.NotEqual(ZoneTimeGrid.None, cells[1 * 3 + 1]);
        Assert.NotEqual(ZoneTimeGrid.None, cells[0 * 3 + 2]);
        Assert.Equal(ZoneTimeGrid.Steps(Vector2.Distance(Vector2.Zero, new Vector2(20, 20)) / 10), cells[1 * 3 + 1]);
        Assert.Equal(ZoneTimeGrid.Steps(Vector2.Distance(Vector2.Zero, new Vector2(36, 4)) / 10), cells[0 * 3 + 2]);
        // The whole cell inside: timed from its own middle.
        Assert.Equal(ZoneTimeGrid.Steps(Vector2.Distance(Vector2.Zero, new Vector2(8, 8)) / 10), cells[0]);
    }

    [Fact]
    public void AnAetheryteOffTheMapIsLeftOutWithItsReason()
    {
        using var ground = Build(Walled());
        var left = new List<(uint, string)>();
        var grid = TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte), (9u, new Vector3(-40, 60, -80))], flying: false, (id, why) => left.Add((id, why)))!;
        Assert.Equal([7u], grid.Aetherytes.Select(a => a.Id));
        Assert.Null(grid.Aetherytes[0].Flying);
        Assert.Equal(9u, Assert.Single(left).Item1);
        Assert.Null(TravelTimeGrid.Build(ground, 1, [(9u, new Vector3(-40, 60, -80))], flying: false));
    }

    /// <summary>
    /// Three islands of ground with nothing between them, west to east: the aetheryte's (x -120 to -10), the middle one (10 to 120) and a
    /// third far east (140 to 240), each 80 yalms deep.
    /// </summary>
    private static ZoneScene Islands() => new ZoneScene.Builder()
        .Floor(-120, -120, -10, -40, 0)
        .Floor(10, -120, 120, -40, 0)
        .Floor(140, -120, 240, -40, 0)
        .Build();

    private static NavLink Link(Vector3 from, Vector3 to, LinkTableKind kind = LinkTableKind.Lift, bool goalInside = false, uint[]? quests = null, int grade = 0, int gil = 0)
        => new(1, 1, kind, new LinkHolder(LinkTrigger.Npc, 1), from, to, 1, 0, 0, gil, quests ?? Array.Empty<uint>(), goalInside, grade, false, 0, "");

    [Fact]
    public void GroundBeyondALinkGetsTheWalkToItTheLinksTimeAndTheWalkAfter()
    {
        using var ground = Build(Islands());
        var holder = new Vector3(-20, 0, -80);
        var landing = new Vector3(20, 0, -80);
        var across = new Vector3(60, 0, -80);
        // Without the zone's links the middle island has no way from the aetheryte.
        Assert.Null(TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false)!.Seconds(7, across, flying: false));

        var grid = TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false, links: [Link(holder, landing)])!;
        // 20 yalms run to the lift (no mount under 40), the lift's 12 seconds, then 40 yalms on foot: the trip doesn't mount again after a link.
        var expected = 20f / 6f + NavFilter.InteractionSeconds(LinkKind.Lift) + 40f / 6f;
        Assert.InRange(grid.Seconds(7, across, flying: false)!.Value, expected - 1, expected + TravelTimeGrid.CellSize / 6f + 1);
        // The aetheryte's own island keeps its times on the ground.
        var near = Aetheryte + new Vector3(10, 0, 0);
        Assert.Equal(TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false)!.Seconds(7, near, flying: false), grid.Seconds(7, near, flying: false));
        // One way: the third island has no link to it, nor does a link back help.
        Assert.Null(grid.Seconds(7, new Vector3(200, 0, -80), flying: false));
    }

    [Fact]
    public void LinksChainButNoneIsTakenAfterOneIntoABuilding()
    {
        using var ground = Build(Islands());
        var first = Link(new Vector3(-20, 0, -80), new Vector3(20, 0, -80));
        var second = Link(new Vector3(110, 0, -80), new Vector3(150, 0, -80));
        var far = new Vector3(200, 0, -80);
        var chained = TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false, links: [first, second])!;
        Assert.NotNull(chained.Seconds(7, far, flying: false));
        // The first goes into a building: the building's ground is reached, nothing beyond it.
        var inside = TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false, links: [first with { GoalInside = true }, second])!;
        Assert.NotNull(inside.Seconds(7, new Vector3(60, 0, -80), flying: false));
        Assert.Null(inside.Seconds(7, far, flying: false));
    }

    [Fact]
    public void ALinkNotEveryCharacterHasIsLeftOutOfTheTable()
    {
        using var ground = Build(Islands());
        var across = new Vector3(60, 0, -80);
        var (holder, landing) = (new Vector3(-20, 0, -80), new Vector3(20, 0, -80));
        Assert.Null(TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false, links: [Link(holder, landing, quests: [65000u])])!
            .Seconds(7, across, flying: false));
        Assert.Null(TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false, links: [Link(holder, landing, kind: LinkTableKind.Cosmoliner, grade: 2)])!
            .Seconds(7, across, flying: false));
        // A ferry with a fare: a trip for another plugin pays none (LinkOffer.Usable), so no trip's estimate counts on it.
        Assert.Null(TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false, links: [Link(holder, landing, kind: LinkTableKind.Ferry, gil: 40)])!
            .Seconds(7, across, flying: false));
        Assert.NotNull(TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false, links: [Link(holder, landing, kind: LinkTableKind.Ferry)])!
            .Seconds(7, across, flying: false));
        // A town's aethernet shard or a district's: each stop must have been attuned (the planner offers only those), which the table
        // can't know.
        foreach (var shard in new[] { LinkTableKind.Shard, LinkTableKind.HousingShard })
            Assert.Null(TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false, links: [Link(holder, landing, kind: shard)])!
                .Seconds(7, across, flying: false));
        // A link whose holder stands on ground the aetheryte can't reach takes nobody anywhere.
        Assert.Null(TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false, links: [Link(new Vector3(200, 0, -80), landing)])!
            .Seconds(7, across, flying: false));
    }

    [Fact]
    public void ALinkNeverMakesARideSlower()
    {
        // A transporter (15 s, 90 yalms at running speed in the search) beside a 150-yalm ride (14.2 s): the flood weighs it cheaper in
        // yalms, the ride is quicker in seconds; the table keeps the ride's time.
        using var ground = Build(Walled());
        var goal = new Vector3(-40, 0, 70);
        var alone = TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false)!.Seconds(7, goal, flying: false)!.Value;
        var withTransporter = TravelTimeGrid.Build(ground, 1, [(7u, Aetheryte)], flying: false, links: [Link(Aetheryte + new Vector3(0, 0, 2), goal, LinkTableKind.Teleporter)])!
            .Seconds(7, goal, flying: false)!.Value;
        Assert.Equal(alone, withTransporter);
    }

    /// <summary>A grid of 3 x 2 cells of 10 yalms from (0, 0): times (in steps) by row, one cell without.</summary>
    private static ZoneTimeGrid Small(bool flying = true)
    {
        ushort[] ground = [20, 40, 60, 30, 50, ZoneTimeGrid.None];
        ushort[] air = [10, 12, 14, 11, 13, 15];
        return new ZoneTimeGrid(5, Vector2.Zero, 10, 3, 2, flying, [new ZoneTimeGrid.AetheryteTimes(3, new Vector3(1, 2, 3), ground, flying ? air : null)]);
    }

    [Fact]
    public void ALookupAtACellsMiddleIsItsTimeAndBetweenCellsABlend()
    {
        var grid = Small();
        // At the middles: the cell's own time (steps of half a second).
        Assert.Equal(10f, grid.Seconds(3, new Vector3(5, 0, 5), flying: false));
        Assert.Equal(25f, grid.Seconds(3, new Vector3(15, 0, 15), flying: false));
        Assert.Equal(6f, grid.Seconds(3, new Vector3(15, 0, 5), flying: true));
        // Halfway between two middles in a row: their mean; in the middle of four: the mean of the four.
        Assert.Equal(15f, grid.Seconds(3, new Vector3(10, 0, 5), flying: false));
        Assert.Equal(17.5f, grid.Seconds(3, new Vector3(10, 0, 10), flying: false)!.Value, 3);
        // A neighbour with no time is left out of the blend: between (2, 0) at 30 s and (2, 1) with none, 30 s.
        Assert.Equal(30f, grid.Seconds(3, new Vector3(25, 0, 10), flying: false));
        // At the grid's edge (no cells beyond): the cells there.
        Assert.Equal(10f, grid.Seconds(3, new Vector3(0.5f, 0, 0.5f), flying: false));
        // The cell with none, near its middle: its neighbours' times blended only where they reach.
        Assert.NotNull(grid.Seconds(3, new Vector3(24, 0, 14), flying: false));
        // Outside the grid, or an unknown aetheryte: none.
        Assert.Null(grid.Seconds(3, new Vector3(-1, 0, 5), flying: false));
        Assert.Null(grid.Seconds(3, new Vector3(5, 0, 21), flying: false));
        Assert.Null(grid.Seconds(4, new Vector3(5, 0, 5), flying: false));
        // A zone without flying answers with the ground's times when asked with flying.
        Assert.Equal(10f, Small(flying: false).Seconds(3, new Vector3(5, 0, 5), flying: true));
    }

    [Fact]
    public void ATableRoundTripsAndNamesWhatItLacks()
    {
        var a = Small();
        var b = new ZoneTimeGrid(6, new Vector2(-100, 40), 32, 2, 1, false, [new ZoneTimeGrid.AetheryteTimes(9, Vector3.Zero, [3, ZoneTimeGrid.None], null)]);
        var skipped = new[] { new TravelTimeTable.Skipped(7, 0, "no aetheryte stands on its ground"), new TravelTimeTable.Skipped(6, 11, "no ground near it on the map") };
        using var file = new MemoryStream();
        var links = "{\"format\": 1}\n"u8.ToArray();
        TravelTimeTable.Write(file, [5, 6, 7], skipped, [a, b], "a test", "2026-12-06", TravelTimeTable.LinksHash(links));

        file.Position = 0;
        var read = TravelTimeTable.Read(file);
        // The links table it was built with: the same file (whatever its line ends) matches, a changed one doesn't.
        Assert.Equal(TravelTimeTable.LinksHash(links), read.Links);
        Assert.Equal(TravelTimeTable.LinksHash("{\"format\": 1}\r\n"u8.ToArray()), read.Links);
        Assert.NotEqual(TravelTimeTable.LinksHash("{\"format\": 2}\n"u8.ToArray()), read.Links);
        Assert.Equal([5u, 6u, 7u], read.Claimed);
        Assert.Equal(new HashSet<uint> { 5, 6 }, read.Zones.ToHashSet());
        Assert.Equal(skipped.OrderBy(s => s.Territory).ThenBy(s => s.Aetheryte), read.Left);
        Assert.Equal("2026-12-06", read.Built);
        Assert.Empty(read.Problems());
        foreach (var zone in new[] { a, b })
        {
            var back = read.Zone(zone.Territory)!;
            Assert.Equal((zone.Origin, zone.CellSize, zone.Columns, zone.Rows, zone.Flying), (back.Origin, back.CellSize, back.Columns, back.Rows, back.Flying));
            for (var i = 0; i < zone.Aetherytes.Count; i++)
            {
                Assert.Equal(zone.Aetherytes[i].Id, back.Aetherytes[i].Id);
                Assert.Equal(zone.Aetherytes[i].From, back.Aetherytes[i].From);
                Assert.Equal(zone.Aetherytes[i].Ground, back.Aetherytes[i].Ground);
                Assert.Equal(zone.Aetherytes[i].Flying, back.Aetherytes[i].Flying);
            }
        }
        Assert.Null(read.Zone(7));
        Assert.Same(read.Zone(5), read.Zone(5));

        // A zone it was built for with neither times nor a reason, or a build that failed: not whole.
        using var lacking = new MemoryStream();
        TravelTimeTable.Write(lacking, [5, 6, 8], [new TravelTimeTable.Skipped(6, 0, TravelTimeTable.Failed + "IOException: gone")], [a], "a test", "2026-12-06");
        lacking.Position = 0;
        var problems = TravelTimeTable.Read(lacking).Problems();
        Assert.Contains(problems, p => p.StartsWith("zone 8:", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("zone 6:", StringComparison.Ordinal) && p.Contains("failed"));
    }

    [Fact]
    public void ADamagedTableIsRefusedNotMisread()
    {
        using var file = new MemoryStream();
        TravelTimeTable.Write(file, [5], [], [Small()], "a test", "2026-12-06");
        var bytes = file.ToArray();
        Assert.Throws<InvalidDataException>(() => TravelTimeTable.Read(new MemoryStream(bytes[..^3])));
        Assert.Throws<InvalidDataException>(() => TravelTimeTable.Read(new MemoryStream("not a table"u8.ToArray())));
        // A zone's packed part spoiled: the list reads, the zone is refused (and the check says so).
        var spoiled = (byte[])bytes.Clone();
        for (var i = spoiled.Length - 12; i < spoiled.Length; i++) spoiled[i] ^= 0x5a;
        var table = TravelTimeTable.Read(new MemoryStream(spoiled));
        Assert.Throws<InvalidDataException>(() => table.Zone(5));
        Assert.NotEmpty(table.Problems());
    }

    [Fact]
    public void TheShippedTableReadsAndCoversTheZonesItWasBuiltFor()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Provenance", "Resources", TravelTimeTable.FileName);
        Assert.True(File.Exists(path), $"no table at {Path.GetFullPath(path)}");
        using var file = File.OpenRead(path);
        var table = TravelTimeTable.Read(file);
        Assert.Empty(table.Problems());
        Assert.NotEmpty(table.Zones);
        // A few megabytes at most.
        Assert.True(file.Length < 4 << 20, $"{file.Length} bytes");
    }

    // The teleport choice's sources.

    private static readonly TripTimeModel Times = new() { InZoneTeleportSeconds = 6f, TeleportSeconds = 9f };

    private static TeleportOption At(uint id, float x, float z, long gil = 100) => new(id, $"Aetheryte {id}", new Vector3(x, 0, z), gil);

    [Fact]
    public void TheTeleportChoiceTakesTheTableAfterTheSavedMapAndBeforeTheStraightLine()
    {
        // The goal 300 yalms east. Aetheryte 1 stands nearest it, but the table knows its way goes round a wall (180 s); aetheryte 2 is
        // further across, 40 s by the table.
        var goal = new Vector3(300, 0, 0);
        var options = new[] { At(1, 280, 40), At(2, 100, 0) };
        var zone = new ZoneTimeGrid(9, new Vector2(250, -50), 100, 1, 1, false,
            [new ZoneTimeGrid.AetheryteTimes(1, Vector3.Zero, [ZoneTimeGrid.Steps(180)], null), new ZoneTimeGrid.AetheryteTimes(2, Vector3.Zero, [ZoneTimeGrid.Steps(40)], null)]);
        var table = Task.FromResult<Func<TeleportOption, TravelTime?>?>(TravelTimeTable.TimesTo(zone, goal, mayFly: false));

        // No saved map: the table decides, and the log says so.
        var noMap = TeleportAsk.ToAnotherZone(options, goal, Times, mayFly: false, (_, _) => Task.FromResult<IReadOnlyList<float?>?>(null), table, now: 0);
        var pick = noMap.Tick(0)!;
        Assert.Equal(2u, pick.Chosen!.Id);
        Assert.All(pick.Considered, c => Assert.Equal(TravelSource.Table, c.Time!.Value.Source));
        Assert.Contains("table", pick.Line);

        // A saved map answers: it comes first.
        var withMap = TeleportAsk.ToAnotherZone(options, goal, Times, mayFly: false,
            (froms, _) => Task.FromResult<IReadOnlyList<float?>?>(froms.Select(p => (float?)(p.X > 200 ? 20f : 60f)).ToList()), table, now: 0);
        var mapped = withMap.Tick(0)!;
        Assert.Equal(1u, mapped.Chosen!.Id);
        Assert.All(mapped.Considered, c => Assert.Equal(TravelSource.Map, c.Time!.Value.Source));

        // A zone the table lacks (its task ends in null): the straight line, which takes the nearer one.
        var none = TeleportAsk.ToAnotherZone(options, goal, Times, mayFly: false, estimate: null, Task.FromResult<Func<TeleportOption, TravelTime?>?>(null), now: 0);
        var straight = none.Tick(0)!;
        Assert.Equal(1u, straight.Chosen!.Id);
        Assert.All(straight.Considered, c => Assert.Equal(TravelSource.Straight, c.Time!.Value.Source));
    }

    [Fact]
    public void AnAetheryteWhoseGroundIsntJoinedToTheGoalsIsLeftOut()
    {
        // Two aetherytes; the goal's cell is reached on the ground from aetheryte 2 only (aetheryte 1 stands on other ground, an island or
        // behind cliffs). The straight line would take aetheryte 1, right beside the goal.
        var goal = new Vector3(5, 0, 5);
        var zone = new ZoneTimeGrid(9, Vector2.Zero, 10, 1, 1, false,
            [new ZoneTimeGrid.AetheryteTimes(1, Vector3.Zero, [ZoneTimeGrid.None], null), new ZoneTimeGrid.AetheryteTimes(2, Vector3.Zero, [ZoneTimeGrid.Steps(70)], null)]);
        Assert.Equal(float.PositiveInfinity, zone.Seconds(1, goal, flying: false));
        // Where no aetheryte reaches (no ground there in the table): unknown, not unreachable.
        var nobody = new ZoneTimeGrid(9, Vector2.Zero, 10, 1, 1, false, [new ZoneTimeGrid.AetheryteTimes(1, Vector3.Zero, [ZoneTimeGrid.None], null)]);
        Assert.Null(nobody.Seconds(1, goal, flying: false));

        var options = new[] { At(1, 6, 6), At(2, 300, 0) };
        var pick = TeleportChoice.Choose(options, TravelTimes.InOrder(TravelTimeTable.TimesTo(zone, goal, mayFly: false),
            TravelTimes.StraightTo(goal, Times, mayFly: false)), Times.TeleportSeconds);
        Assert.Equal(2u, pick.Chosen!.Id);
        Assert.Contains("Aetheryte 1 (100 gil, no way from there (table))", pick.Line);
    }

    [Fact]
    public void TheTableIsWaitedForABoundedTimeLikeTheMap()
    {
        var goal = new Vector3(300, 0, 0);
        var options = new[] { At(1, 280, 40), At(2, 100, 0) };
        var unpacking = new TaskCompletionSource<Func<TeleportOption, TravelTime?>?>();
        var ask = TeleportAsk.ToAnotherZone(options, goal, Times, mayFly: false, estimate: null, unpacking.Task, now: 10);
        Assert.Null(ask.Tick(10.2));
        unpacking.SetResult(o => o.Id == 1 ? new TravelTime(200, TravelSource.Table) : new TravelTime(40, TravelSource.Table));
        Assert.Equal(2u, ask.Tick(10.3)!.Chosen!.Id);

        // A table still unpacking when the wait is over: the straight line, and the log says the table was late.
        var slow = TeleportAsk.ToAnotherZone(options, goal, Times, mayFly: false, estimate: null, new TaskCompletionSource<Func<TeleportOption, TravelTime?>?>().Task, now: 10);
        Assert.Null(slow.Tick(11));
        Assert.Equal(1u, slow.Tick(10 + TeleportAsk.MapWait + 0.01)!.Chosen!.Id);
        Assert.Contains("table wasn't read", slow.Line);
    }
}
