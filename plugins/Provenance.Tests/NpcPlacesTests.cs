using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Provenance.Core.Logic.Catalog;
using Xunit;

namespace Provenance.Tests;

/// <summary>The shipped table of where vendors stand (Resources/vendors.json).</summary>
public sealed class NpcPlacesTests
{
    private static Stream Json(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));

    [Fact]
    public void A_place_has_a_height_only_where_the_table_gives_one()
    {
        var places = new Dictionary<uint, NpcPlace>();
        NpcPlaces.Read(Json("""{"source":"x","generated":"2026-11-18","vendors":{"1000999":[128,-28.8,197.5],"1027541":[820,12.5,-3,82.1]}}"""), places);
        Assert.Equal(new NpcPlace(128, new Vector2(-28.8f, 197.5f)), places[1000999]);
        Assert.Null(places[1000999].Height);
        Assert.Equal(new NpcPlace(820, new Vector2(12.5f, -3f), 82.1f), places[1027541]);
    }

    [Fact]
    public void The_shipped_table_says_which_of_Eulmores_floors_a_vendor_is_on()
    {
        var places = new Dictionary<uint, NpcPlace>();
        using (var shipped = File.OpenRead(Shipped())) NpcPlaces.Read(shipped, places);
        // Eulmore lies in floors over each other: this one is 82 up.
        Assert.InRange(places[1027541].Height ?? 0, 81.5f, 82.5f);
    }

    private static string Shipped([CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "Provenance", "Resources", "vendors.json");

    [Fact]
    public void What_was_read_before_a_broken_entry_stays()
    {
        var places = new Dictionary<uint, NpcPlace>();
        Assert.ThrowsAny<System.Exception>(() => NpcPlaces.Read(Json("""{"vendors":{"1":[128,1,2],"2":["oops"],"3":[129,3,4]}}"""), places));
        Assert.Equal(new uint[] { 1 }, places.Keys);
    }
}
