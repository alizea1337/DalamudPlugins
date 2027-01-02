using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>The shipped table of the zones' own links (links.json): what is written is read back, other formats are refused.</summary>
public class NavLinkTableTests
{
    private static readonly LinkTable Sample = new(
        new[]
        {
            new WarpLink(128, LinkTableKind.Lift, 131092, new LinkHolder(LinkTrigger.Npc, 1003597), new Vector3(8.2f, 40f, 17.8f), new Vector3(-10.5f, 91.5f, -16.4f),
                "Ride Lift to the Airship Landing", "Proceed to the airship landing?", 0, new uint[0], GoalInside: false, Grade: 0),
            new WarpLink(129, LinkTableKind.Interior, 131172, new LinkHolder(LinkTrigger.Npc, 1009944), new Vector3(-152.7f, 2.9f, 243.2f), new Vector3(-151.9f, -129.4f, 259.6f),
                "", "Enter the Rogues' Guild?", 0, new uint[] { 65638 }, GoalInside: true, Grade: 0),
        },
        new[]
        {
            new LinkNetwork(1310, LinkTableKind.Cosmoliner, new[]
            {
                new NetworkStop(new LinkHolder(LinkTrigger.Object, 2015062), new Vector3(-164.1f, 0.5f, 83.5f), new Vector3(-164.1f, 0.5f, 83.5f), 11, 5456, 138, 0),
                new NetworkStop(new LinkHolder(LinkTrigger.Object, 2015065), new Vector3(733.9f, 218.8f, -101f), new Vector3(733.9f, 218.8f, -101f), 14, 5459, 151, 0),
            }),
        });

    [Fact]
    public void WhatIsWrittenIsReadBack()
    {
        using var stream = new MemoryStream();
        Sample.Write(stream, "test", "2026-11-30");
        stream.Position = 0;

        var read = LinkTable.Read(stream);

        Assert.Equal(2, read.Warps.Count);
        var guild = read.Warps[1];
        Assert.Equal((129u, LinkTableKind.Interior, 131172u, true), (guild.Territory, guild.Kind, guild.Warp, guild.GoalInside));
        Assert.Equal(new LinkHolder(LinkTrigger.Npc, 1009944), guild.Holder);
        Assert.Equal(new[] { 65638u }, guild.Quests);
        Assert.Equal("Enter the Rogues' Guild?", guild.Question);
        Assert.True(Vector3.Distance(new Vector3(-151.9f, -129.4f, 259.6f), guild.To) < 0.01f);
        var stops = Assert.Single(read.Networks).Stops;
        Assert.Equal(151, stops[1].Grade);
        Assert.Equal(LinkTrigger.Object, stops[0].Trigger.Type);
    }

    [Fact]
    public void AnotherFormatIsRefused()
    {
        var text = "{\"format\":99,\"warps\":[],\"networks\":[]}";
        Assert.Throws<InvalidDataException>(() => LinkTable.Read(new MemoryStream(Encoding.UTF8.GetBytes(text))));
    }

    [Fact]
    public void TheShippedTableReadsAndHoldsTheLinksTheBenchFound()
    {
        LinkTable table;
        using (var file = File.OpenRead(Shipped())) table = LinkTable.Read(file);

        // Limsa's lift up to the airship landing, with the question the Yes/No is answered by.
        var lift = Assert.Single(table.Warps, w => w.Warp == 131092);
        Assert.Equal((128u, LinkTableKind.Lift, LinkTrigger.Npc, 1003597u), (lift.Territory, lift.Kind, lift.Holder.Type, lift.Holder.Id));
        Assert.True(lift.To.Y - lift.From.Y > 40, "the lift goes up to the landing");
        // Into the Rogues' Guild only when the goal is inside; quest-only NPCs ("Return to the goodly adventurer?") are left out.
        Assert.True(Assert.Single(table.Warps, w => w.Warp == 131172).GoalInside);
        Assert.DoesNotContain(table.Warps, w => w.Warp == 131220);
        // A ferry that costs gil is in the table like any other.
        Assert.Equal(40, Assert.Single(table.Warps, w => w.Warp == 131134).Gil);
        // Mist's aethernet reaches its subdivision; Oizys's cosmoliners carry their grades.
        var mist = Assert.Single(table.Networks, n => n.Territory == 339);
        Assert.Contains(mist.Stops, s => s.Half == 1);
        Assert.Contains(mist.Stops, s => s.Half == 0);
        var oizys = Assert.Single(table.Networks, n => n.Territory == 1310);
        Assert.Equal(new[] { 138, 138, 138, 151, 182 }, oizys.Stops.Select(s => s.Grade).OrderBy(g => g));
    }

    [Fact]
    public void NoLinkOfTheShippedTableThatCostsGilIsOfferedWhenPaidLinksAreLeftOut()
    {
        LinkTable table;
        using (var file = File.OpenRead(Shipped())) table = LinkTable.Read(file);
        var zones = table.Warps.Select(w => w.Territory).Concat(table.Networks.Select(n => n.Territory)).Distinct().ToList();

        // Upper La Noscea's ferry to Jijiroon's Trading Post costs 40 gil.
        Assert.Contains(LinkOffer.Usable(ZoneLinks.Of(table, 139), new LinkFacts(), default), l => l.Id == 131113 && l.Gil == 40);
        foreach (var zone in zones)
            Assert.DoesNotContain(LinkOffer.Usable(ZoneLinks.Of(table, zone), new LinkFacts(), new LinkRules(NoPaid: true)), l => l.Gil > 0);
    }

    [Theory]
    // Zone, the holder's warp, the quest after which nobody stands there any more, and the warp of whoever stands there from then on.
    [InlineData(612u, 131254u, 68572u, 131299u)] // the guard at Virdjala
    [InlineData(620u, 131277u, 68077u, 131271u)] // the gate of Specula Imperatoris, in
    [InlineData(620u, 131278u, 68077u, 131272u)] // and out
    public void AHolderTheStoryTakesAwayIsNotOfferedOnceItsQuestIsDone(uint zone, uint warp, uint quest, uint after)
    {
        LinkTable table;
        using (var file = File.OpenRead(Shipped())) table = LinkTable.Read(file);
        uint[] Offered(params uint[] done) => LinkOffer.Usable(ZoneLinks.Of(table, zone), new LinkFacts { QuestDone = done.Contains }, default).Select(l => l.Id).ToArray();

        Assert.Contains(warp, Offered());
        Assert.DoesNotContain(warp, Offered(quest));
        Assert.Contains(after, Offered(quest));
    }

    [Fact]
    public void TheShippedTableKnowsWhereATownsCrystalsStand()
    {
        LinkTable table;
        using (var file = File.OpenRead(Shipped())) table = LinkTable.Read(file);
        // Drawn on another floor's map than their zone's own, so no map marker places them.
        Assert.Equal(new Vector3(-98.23f, 42.37f, 88.47f), table.CrystalPlace(37)); // Ul'dah - Steps of Thal: Alchemists' Guild
        Assert.Equal(new Vector3(0.02f, 82f, 0.94f), table.CrystalPlace(134)); // Eulmore's aetheryte
        Assert.Null(table.CrystalPlace(uint.MaxValue));
        // A gate or landing has no crystal, and other networks' rows aren't aetherytes.
        foreach (var network in table.Networks)
            foreach (var stop in network.Stops.Where(s => s.ArrivalOnly || network.Kind != LinkTableKind.Shard))
                Assert.True(table.CrystalPlace(stop.Row) is not { } at || at != stop.At);
    }

    [Fact]
    public void TheShippedTimesCountNoFerryWithAFare()
    {
        LinkTable table;
        using (var file = File.OpenRead(Shipped())) table = LinkTable.Read(file);
        // Upper La Noscea's ferry between its two shores (40 gil), each way; its other links stay in the times.
        var links = ZoneLinks.Of(table, 139);
        Assert.Equal([131113u, 131114u], links.Where(l => l.Paid).Select(l => l.Warp).Order());
        Assert.All(links.Where(l => l.Paid), l => Assert.False(TravelTimeGrid.ForEveryone(l)));
        Assert.All(links.Where(l => l.Paid), l => Assert.True(TravelTimeGrid.ForEveryone(l with { Gil = 0 })));

        // The table shipped was built by that rule: on foot only a 40 gil ferry joins Costa del Sol (11) and Wineport (12) in Eastern La Noscea.
        using var times = File.OpenRead(Path.Combine(Path.GetDirectoryName(Shipped())!, TravelTimeTable.FileName));
        var zone = TravelTimeTable.Read(times).Zone(137)!;
        var wineport = new Vector3(-20, 71, 2);
        Assert.Equal(float.PositiveInfinity, zone.Seconds(11, wineport, flying: false));
        Assert.InRange(zone.Seconds(12, wineport, flying: false)!.Value, 0f, 10f);
    }

    private static string Shipped()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            foreach (var path in new[] { Path.Combine(dir.FullName, "Provenance", "Resources", "links.json"), Path.Combine(dir.FullName, "plugins", "Provenance", "Resources", "links.json") })
                if (File.Exists(path)) return path;
        throw new FileNotFoundException("Provenance/Resources/links.json wasn't found above " + AppContext.BaseDirectory);
    }

    [Theory]
    [InlineData(LinkTableKind.Lift, LinkKind.Lift)]
    [InlineData(LinkTableKind.Elevator, LinkKind.Lift)]
    [InlineData(LinkTableKind.Ferry, LinkKind.Transporter)]
    [InlineData(LinkTableKind.Interior, LinkKind.Transporter)]
    [InlineData(LinkTableKind.HousingShard, LinkKind.WardSubdivision)]
    [InlineData(LinkTableKind.Cosmoliner, LinkKind.Cosmoliner)]
    public void EachKindHasTheGroundMapsName(LinkTableKind kind, LinkKind ground) => Assert.Equal(ground, LinkTable.GroundKind(kind));
}
