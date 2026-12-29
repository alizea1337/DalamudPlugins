using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Links;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Walking into a zone across its border (<see cref="BorderRoutes"/>): when no unlocked aetheryte or shard leads into the goal's zone, the
/// trip starts in a zone it can reach (the one it stands in, or one with an unlocked aetheryte) and crosses one or more zone lines from the
/// shipped table (<see cref="ZoneBorders"/>, built by <c>navlab borders</c> from the zones' ExitRange instances).
/// </summary>
public class ZoneBorderTests
{
    // Ul'dah as the layout files have it (navlab borders --zone 130 / 131 --list): Steps of Nald's zone lines into Steps of Thal and the
    // Thanalans, each with the spot it lands on.
    private const uint Nald = 130, Thal = 131, Western = 140, Central = 141;
    private static readonly ZoneBorder NaldToThalNorth = new(Nald, Thal, new Vector3(98.9f, 8.2f, -105.4f), new Vector3(100.4f, 4.0f, -103.4f));
    private static readonly ZoneBorder NaldToThalWest = new(Nald, Thal, new Vector3(-114.6f, 10.7f, 9.9f), new Vector3(-104.8f, 7.0f, 8.9f));
    private static readonly ZoneBorder NaldToWestern = new(Nald, Western, new Vector3(-185.7f, 17.3f, -14.8f), new Vector3(461.6f, 95.9f, 158.4f));
    private static readonly ZoneBorder ThalToCentral = new(Thal, Central, new Vector3(169.7f, 4f, 45.5f), new Vector3(23.5f, 17.6f, 566.5f));
    private static readonly ZoneBorder ThalToNald = new(Thal, Nald, new Vector3(88.1f, 6.4f, -114.1f), new Vector3(86.8f, 4.0f, -115.2f));
    private static readonly ZoneBorders Uldah = new([NaldToThalNorth, NaldToThalWest, NaldToWestern, ThalToCentral, ThalToNald]);

    private static readonly Vector3 NaldAetheryte = new(-144.5f, -1.3f, -169.6f);

    [Fact]
    public void A_zone_without_an_aetheryte_is_walked_into_from_the_neighbour_whose_aetheryte_is_unlocked()
    {
        var route = BorderRoutes.Find(Uldah, Thal, new Vector3(60f, 4f, -60f), [new BorderStart(Nald, NaldAetheryte, BorderRoutes.TeleportExtra)]);

        Assert.NotNull(route);
        Assert.Equal(Nald, route!.Start);
        Assert.Equal([NaldToThalNorth], route.Lines);
    }

    [Fact]
    public void The_walk_across_a_line_is_known_up_to_where_it_comes_out()
    {
        var route = new BorderRoute([NaldToThalNorth, ThalToCentral]);
        // Aetheryte to the first line (251.8), its arrival to the second (164.2), and two zone changes.
        Assert.Equal(251.8f + 164.2f + 2 * BorderRoutes.CrossingExtra, route.YalmsFrom(NaldAetheryte), 0.5f);
        Assert.Equal(BorderRoutes.UnknownWalk + 164.2f + 2 * BorderRoutes.CrossingExtra, route.YalmsFrom(null), 0.5f);
    }

    [Fact]
    public void Of_several_lines_into_the_goal_zone_the_one_that_leaves_the_shortest_way_on_is_taken()
    {
        // The leve counter by the western gate: the western line is nearer though the northern one is nearer the aetheryte.
        var route = BorderRoutes.Find(Uldah, Thal, new Vector3(-130f, 7f, 12f), [new BorderStart(Nald, NaldAetheryte, BorderRoutes.TeleportExtra)]);

        Assert.Equal([NaldToThalWest], route!.Lines);
    }

    [Fact]
    public void A_line_that_did_not_open_is_left_out_and_the_way_goes_over_another()
    {
        var shut = Uldah.Without([NaldToThalWest]);
        (ReachWay Way, BorderRoute? Border) From(ZoneBorders table) => ZoneReach.Way(table, Thal, new Vector3(-130f, 7f, 12f), Nald, [], _ => false, useAethernet: true,
            () => [new BorderStart(Nald, NaldToThalWest.At, 0f)]);

        Assert.Equal([NaldToThalWest], From(Uldah).Border!.Lines);
        Assert.Equal([NaldToThalNorth], From(shut).Border!.Lines);
        // Both shut: no way in is known, and the trip says so.
        Assert.Equal(ReachWay.None, From(Uldah.Without([NaldToThalWest, NaldToThalNorth])).Way);
        // The line back is another one.
        Assert.Contains(ThalToNald, shut.From(Thal));
        Assert.Same(Uldah, Uldah.Without([]));
    }

    [Fact]
    public void Two_borders_are_crossed_when_one_does_not_reach()
    {
        var route = BorderRoutes.Find(Uldah, Central, new Vector3(-100f, 0f, -380f), [new BorderStart(Nald, NaldAetheryte, BorderRoutes.TeleportExtra)]);

        // The northern line: 252 yalms from the aetheryte, then 165 across Steps of Thal (the western one: 182, then 278).
        Assert.Equal([NaldToThalNorth, ThalToCentral], route!.Lines);
    }

    [Fact]
    public void Standing_beside_the_border_walks_across_instead_of_teleporting_to_another_neighbour()
    {
        // New Gridania's and the North Shroud's lines into the Central Shroud (borders.json); the goal near Bentbranch, the character at
        // New Gridania's gate, Fallgourd Float's aetheryte unlocked in the North Shroud.
        var shroud = new ZoneBorders([
            new ZoneBorder(132, 148, new Vector3(170.08f, -10.61f, 159.04f), new Vector3(128.94f, 24.95f, -305.2f)),
            new ZoneBorder(154, 148, new Vector3(31.97f, -16.48f, 547.64f), new Vector3(-500.48f, 72.72f, -333.04f)),
        ]);
        var here = new Vector3(160f, -10f, 150f);

        var route = BorderRoutes.Find(shroud, 148, new Vector3(20f, -5f, -200f),
            [new BorderStart(132, here, 0f), new BorderStart(154, new Vector3(-40f, -3f, 300f), BorderRoutes.TeleportExtra)]);

        Assert.Equal(132u, route!.Start);
    }

    [Fact]
    public void No_route_without_a_start_next_to_the_goal_within_the_border_limit()
    {
        Assert.Null(BorderRoutes.Find(Uldah, Thal, null, [new BorderStart(Western, null, BorderRoutes.TeleportExtra)]));
        Assert.Null(BorderRoutes.Find(Uldah, Central, null, [new BorderStart(Nald, NaldAetheryte, 0f)], mostBorders: 1));
        Assert.Null(BorderRoutes.Find(Uldah, Thal, null, []));
    }

    [Fact]
    public void A_start_in_the_goal_zone_itself_needs_no_border()
    {
        Assert.Null(BorderRoutes.Find(Uldah, Thal, null, [new BorderStart(Thal, null, 0f)]));
    }

    [Fact]
    public void The_shipped_table_reads_back_what_was_written()
    {
        using var stream = new MemoryStream();
        Uldah.Write(stream, "test", "2026-12-20");
        stream.Position = 0;

        var read = ZoneBorders.Read(stream);

        Assert.Equal(Uldah.All, read.All);
        Assert.Equal([NaldToThalNorth, NaldToThalWest], read.Into(Thal).OrderBy(b => b.At.Z).ToList());
    }
    // The reach rule (ZoneReach): one answer for Travel and for every check, so a check never says yes to a place a trip can't get to.
    private static readonly Vector3 NaldGate = new(95f, 6f, -100f);

    private static (ReachWay Way, BorderRoute? Border) Reach(uint zone, uint here, bool fromHere, IReadOnlyCollection<uint> teleports, uint shardZone = 0,
        bool useAethernet = true, bool borders = true)
        => ZoneReach.Way(Uldah, zone, null, here, teleports, z => z == shardZone, useAethernet,
            () => ZoneReach.Starts(here, NaldGate, fromHere, teleports.Select(z => new TeleportPlace(z, z == Nald ? NaldAetheryte : null)), [], useAethernet), borders);

    [Fact]
    public void The_reach_rule_takes_the_zone_it_stands_in_then_a_teleport_then_the_aethernet_then_a_border()
    {
        Assert.Equal(ReachWay.Here, Reach(Thal, Thal, fromHere: false, []).Way);
        Assert.Equal(ReachWay.Teleport, Reach(Thal, Western, fromHere: false, [Thal, Nald], shardZone: Thal).Way);
        Assert.Equal(ReachWay.Aethernet, Reach(Thal, Western, fromHere: false, [Nald], shardZone: Thal).Way);
        var border = Reach(Thal, Western, fromHere: false, [Nald]);
        Assert.Equal(ReachWay.Border, border.Way);
        Assert.Equal(Nald, border.Border!.Start);
    }

    [Fact]
    public void A_trip_that_may_not_hop_or_plans_no_border_has_no_such_way()
    {
        Assert.Equal(ReachWay.Border, Reach(Thal, Western, fromHere: false, [Nald], shardZone: Thal, useAethernet: false).Way);
        Assert.Equal(ReachWay.None, Reach(Thal, Western, fromHere: false, [Nald], borders: false).Way);
    }

    [Fact]
    public void A_zone_walked_into_is_a_start_for_a_trip_from_there_but_not_for_a_check_on_a_later_trip()
    {
        // Standing in Steps of Nald with no aetheryte there unlocked: walking across from here works now, a later trip couldn't come back.
        Assert.Equal(ReachWay.Border, Reach(Thal, Nald, fromHere: true, [Western]).Way);
        Assert.Equal(ReachWay.None, Reach(Thal, Nald, fromHere: false, [Western]).Way);
    }

    [Fact]
    public void Starts_take_every_unlocked_destination_and_shards_only_where_the_aethernet_is_allowed()
    {
        var teleports = new[] { new TeleportPlace(Nald, NaldAetheryte), new TeleportPlace(341, null) }; // 341: an estate's ward counts too
        var shards = new[] { new ShardPlace(Thal, null, Nald) };

        var fromHere = ZoneReach.Starts(Nald, NaldGate, fromHere: true, teleports, shards, useAethernet: true);
        var check = ZoneReach.Starts(Nald, NaldGate, fromHere: false, teleports, shards, useAethernet: false);

        Assert.Equal([new BorderStart(Nald, NaldGate, 0f), new BorderStart(341, null, BorderRoutes.TeleportExtra),
            new BorderStart(Thal, null, ZoneReach.AethernetHopYalms)], fromHere);
        Assert.Equal([new BorderStart(Nald, NaldAetheryte, BorderRoutes.TeleportExtra), new BorderStart(341, null, BorderRoutes.TeleportExtra)], check);
    }

    [Fact]
    public void Coming_out_where_a_zone_line_lands_is_a_walk_across_it_and_anywhere_else_is_not()
    {
        // The lines between Western La Noscea and Middle La Noscea (borders.json), flown across in the report of 24 Dec 2026.
        const uint western = 138, middle = 134;
        var lines = new ZoneBorders([
            new(western, middle, new Vector3(820.14f, 61.62f, 405.97f), new Vector3(-361.8f, 32.38f, -587.33f)),
            new(middle, western, new Vector3(-388.1f, 83.37f, -607.24f), new Vector3(804.67f, 50.54f, 376.29f)),
        ]);
        Assert.True(lines.Crossed(western, middle, new Vector3(-361.3f, 51.1f, -586.7f)));
        Assert.True(lines.Crossed(middle, western, new Vector3(807.2f, 53.9f, 378.3f)));
        // Summoned elsewhere in the same zone, into another one, or by a line that leads the other way.
        Assert.False(lines.Crossed(western, middle, new Vector3(-300f, 51.1f, -586.7f)));
        Assert.False(lines.Crossed(western, 130, new Vector3(-361.3f, 51.1f, -586.7f)));
        Assert.False(lines.Crossed(western, middle, new Vector3(807.2f, 53.9f, 378.3f)));
    }
}
