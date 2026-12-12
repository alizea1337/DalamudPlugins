using System;
using System.IO;
using System.Numerics;
using Provenance.Core.Logic.Catalog;
using Xunit;

namespace Provenance.Tests;

public class NpcRolesTests
{
    private const string Json = """
        {"source":"x","generated":"2026-12-12","roles":{
          "mender":{"129":[[1001,10,10],[1002,-50,0]],"131":[[1003,0,0]]},
          "scrip":{"129":[[2001,5,5]]}}}
        """;

    private static NpcRoles Table() => NpcRoles.Parse(Json);

    [Fact]
    public void NearestPicksTheCloserNpcInTheZone()
    {
        var npc = Table().Nearest(NpcRole.Mender, 129, new Vector2(-40, 0));
        Assert.Equal(1002u, npc!.NpcId);
        Assert.Equal(new Vector2(-50, 0), npc.Position);
    }

    [Fact]
    public void NearestIgnoresOtherZonesAndRoles()
    {
        Assert.Equal(1003u, Table().Nearest(NpcRole.Mender, 131, new Vector2(500, 500))!.NpcId);
        Assert.Equal(2001u, Table().Nearest(NpcRole.ScripExchange, 129, new Vector2(-50, 0))!.NpcId);
    }

    [Fact]
    public void NoNpcOfTheRoleInTheZoneGivesNone()
    {
        Assert.Null(Table().Nearest(NpcRole.Mender, 132, Vector2.Zero));
        Assert.Null(Table().Nearest(NpcRole.Appraiser, 129, Vector2.Zero));
        Assert.Empty(Table().In(NpcRole.Mender, 132));
    }

    [Fact]
    public void AtTheSameDistanceTheLowerNpcIdWins()
    {
        var table = NpcRoles.Parse("""{"roles":{"mender":{"1":[[9,10,0],[4,-10,0]]}}}""");
        Assert.Equal(4u, table.Nearest(NpcRole.Mender, 1, Vector2.Zero)!.NpcId);
    }

    [Fact]
    public void AnUnknownRoleNameInTheFileIsSkipped()
    {
        var table = NpcRoles.Parse("""{"roles":{"jester":{"1":[[9,0,0]]},"mender":{"1":[[4,0,0]]}}}""");
        Assert.Equal(4u, table.Nearest(NpcRole.Mender, 1, Vector2.Zero)!.NpcId);
    }

    [Fact]
    public void TheShippedTableHasMendersScripExchangesAndAppraisers()
    {
        var table = NpcRoles.Parse(ShippedJson());
        foreach (var role in new[] { NpcRole.Mender, NpcRole.ScripExchange, NpcRole.TomestoneMerchant, NpcRole.Appraiser })
            Assert.NotEmpty(table.Zones(role));
        // Limsa Lominsa Lower Decks (129) has a scrip exchange, a mender and an appraiser.
        Assert.NotNull(table.Nearest(NpcRole.Mender, 129, Vector2.Zero));
        Assert.NotNull(table.Nearest(NpcRole.ScripExchange, 129, Vector2.Zero));
        Assert.NotNull(table.Nearest(NpcRole.Appraiser, 129, Vector2.Zero));
    }

    private static string ShippedJson()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            foreach (var path in new[] { Path.Combine(dir.FullName, "Provenance", "Resources", "npcroles.json"), Path.Combine(dir.FullName, "plugins", "Provenance", "Resources", "npcroles.json") })
                if (File.Exists(path)) return File.ReadAllText(path);
        throw new FileNotFoundException("Provenance/Resources/npcroles.json wasn't found above " + AppContext.BaseDirectory);
    }
}
