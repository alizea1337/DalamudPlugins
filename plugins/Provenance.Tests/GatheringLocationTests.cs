using System;
using System.IO;
using System.Text.Json;
using Xunit;

namespace Provenance.Tests;

public class GatheringLocationTests
{
    // ExportedGatheringPoint centres and radii in The Tempest and Yak T'el. A re-export can mix
    // pre-move and current positions for the same point. Keep at least one usable approach per ID.
    [Theory]
    [InlineData(-80.3771, -617.513, 139, 34462)]
    [InlineData(647.735, 46.9015, 151, 34481, 34483)]
    [InlineData(-439.698, -103.863, 108, 34767, 34768)]
    [InlineData(-445.566, -588.209, 104, 34780, 34783, 34784)]
    [InlineData(-0.711288, -4.91221, 115, 34835, 34836, 34837, 34838)]
    [InlineData(-111.379, -483.91, 159, 34892)]
    [InlineData(329.303, -329.512, 124, 34907, 34908)]
    [InlineData(-81.5872, 663.24, 118, 34998, 34999)]
    public void Shipped_approaches_stay_in_the_current_gathering_area(double x, double z, int radius, params int[] ids)
    {
        using var nodes = Shipped();
        foreach (var id in ids)
        {
            var spots = nodes.RootElement.GetProperty("points").GetProperty(id.ToString());
            Assert.NotEmpty(spots.EnumerateArray());
            foreach (var spot in spots.EnumerateArray())
            {
                var dx = spot[0].GetDouble() - x;
                var dz = spot[2].GetDouble() - z;
                // Allow the same two yalms as the merge tolerance for recorded spots.
                Assert.True(Math.Sqrt(dx * dx + dz * dz) <= radius + 2, $"Point {id} is outside its area at {spot}.");
            }
        }
    }

    private static JsonDocument Shipped()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "plugins", "Provenance", "Resources", "nodes.json");
            if (File.Exists(path)) return JsonDocument.Parse(File.ReadAllBytes(path));
        }
        throw new FileNotFoundException("Provenance/Resources/nodes.json");
    }
}
