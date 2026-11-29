using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class SavedLandingTests
{
    private static SavedLanding Spot(uint npc, uint territory, float x, float z, float standX = 0, float standZ = 0)
        => new() { Npc = npc, Name = "npc" + npc, Territory = territory, NpcX = x, NpcY = 2, NpcZ = z, X = standX, Y = 1.7f, Z = standZ };

    [Fact]
    public void ATripToTheNpcUsesItsSpotOnlyInItsZoneAndCloseBy()
    {
        var saved = new List<SavedLanding> { Spot(1052605, 1237, -18.9f, 18.8f, -16f, 16.1f) };
        Assert.Equal(1052605u, SavedLandings.For(saved, 1237, new Vector2(-18f, 19f))!.Npc);
        Assert.Null(SavedLandings.For(saved, 1291, new Vector2(-18f, 19f)));
        Assert.Null(SavedLandings.For(saved, 1237, new Vector2(-10f, 19f)));
    }

    [Fact]
    public void TheNearestOfTwoNpcsWinsAndSavingAgainReplaces()
    {
        var saved = new List<SavedLanding> { Spot(1, 1, 0, 0), Spot(2, 1, 2, 0) };
        Assert.Equal(2u, SavedLandings.For(saved, 1, new Vector2(1.8f, 0))!.Npc);
        SavedLandings.Save(saved, Spot(1, 1, 0, 0, 5, 5));
        Assert.Equal(2, saved.Count);
        Assert.Equal(5, SavedLandings.For(saved, 1, Vector2.Zero)!.X);
    }
}
