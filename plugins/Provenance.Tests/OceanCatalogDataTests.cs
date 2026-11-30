using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Provenance.Core.Logic.Fishing;
using Xunit;

namespace Provenance.Tests;

public class OceanCatalogDataTests
{
    [Fact]
    public void Shipped_Galadion_fish_distinguish_points_time_of_day_and_extra_hooks()
    {
        using var fish = Shipped();
        var rows = fish.RootElement.GetProperty("fish");
        // GatherBuddy's 5.2 fishing records: Rosy Bream and Casket Oyster.
        Assert.Equal(new VoyageCatch(34, VoyageTime.Always, 3), VoyageCatch.Read(rows.GetProperty("28939")));
        Assert.Equal(VoyageTime.Day, VoyageCatch.Read(rows.GetProperty("29753"))?.Times);
        Assert.Null(VoyageCatch.Read(rows.GetProperty("4776")));
    }

    private static JsonDocument Shipped()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "plugins", "Provenance", "Resources", "fish.json");
            if (File.Exists(path)) return JsonDocument.Parse(File.ReadAllBytes(path));
        }
        throw new FileNotFoundException("Provenance/Resources/fish.json");
    }

    [Fact]
    public void Every_shipped_voyage_species_has_a_score_and_time_band()
    {
        using var fish = Shipped();
        var ocean = fish.RootElement.GetProperty("fish").EnumerateObject()
            .Where(p => p.Value.GetProperty("ocean").GetBoolean()).ToArray();
        Assert.Equal(259, ocean.Length);
        Assert.All(ocean, p => Assert.NotNull(VoyageCatch.Read(p.Value)));
    }
}
