using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>The shipped Ocean Fishing table (Resources/oceanfish.json, built by tools/OceanFishData from the community sheet).</summary>
public class OceanFactsTests
{
    private const uint Ragworm = 29714, Krill = 29715, PlumpWorm = 29716;

    [Fact]
    public void The_table_has_per_bait_windows_and_both_multi_hook_yields()
    {
        var facts = Shipped();
        // The one yield the old data had wrong (Double Hook 2): the community table has 4, and 7 with Triple Hook.
        var jade = facts[40538];
        Assert.Equal(new OceanYield(4, 4), jade.DoubleHook);
        Assert.Equal(new OceanYield(7, 7), jade.TripleHook);
        // Merman's Mane: 2-3 s on every plain bait (the old window was 2-30 s whatever the bait).
        var mane = facts[29766];
        Assert.Equal((2.0, 3.0), mane.Bites[Krill]);
        Assert.Equal(Tug.Strong, mane.Tug);
        Assert.Equal(HookSet.Powerful, mane.HookSet);
        Assert.True(mane.Spectral);
        Assert.Equal(OceanRegion.Indigo, mane.Region);
        Assert.Equal(VoyageTime.Always, mane.Times);
        Assert.Equal(94, mane.Points);
        Assert.False(mane.NeedsIntuition);
    }

    [Fact]
    public void Every_fish_in_the_table_is_in_the_fish_data_and_bait_windows_are_sane()
    {
        var facts = Shipped();
        Assert.True(facts.Count >= 258);
        using var fish = JsonDocument.Parse(File.ReadAllBytes(Resource("fish.json")));
        var known = fish.RootElement.GetProperty("fish");
        foreach (var f in facts.Values)
        {
            Assert.True(known.TryGetProperty(f.ItemId.ToString(), out _), $"{f.ItemId} isn't in fish.json");
            Assert.All(f.Bites.Values, b => Assert.True(b.From > 0 && b.Until >= b.From));
        }
        // Only fish caught by mooching have no bait window.
        Assert.True(facts.Values.Count(f => f.Bites.Count == 0) < 30);
        Assert.Contains(facts.Values, f => f.Region == OceanRegion.Ruby && f.Bites.ContainsKey(PlumpWorm));
        Assert.Contains(facts.Values, f => f.NeedsIntuition && f.Bites.ContainsKey(Ragworm));
    }

    [Fact]
    public void The_table_says_its_format_and_the_reader_skips_what_it_cant_read()
    {
        using (var doc = JsonDocument.Parse(File.ReadAllBytes(Resource("oceanfish.json"))))
            Assert.Equal(OceanFacts.Format, doc.RootElement.GetProperty("format").GetInt32());
        const string row = "{\"route\":\"indigo\",\"stop\":\"Galadion\",\"flags\":\"\",\"spectral\":true,\"times\":7,\"points\":94,"
                           + "\"dh\":[2,3],\"th\":[3,5],\"tug\":\"Strong\",\"hookset\":\"Powerful\",\"bites\":{\"29715\":[2,3]}}";
        static System.Collections.Generic.IReadOnlyDictionary<uint, OceanFishFacts> Read(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return OceanFacts.Read(doc.RootElement);
        }
        // A table from before the format key, and a broken row next to a good one: the good rows are read.
        Assert.Single(Read($"{{\"fish\":{{\"29766\":{row}}}}}"));
        Assert.Equal([29766u], Read($"{{\"format\":1,\"fish\":{{\"29766\":{row},\"29767\":{{\"route\":\"indigo\"}}}}}}").Keys);
        // A later format this build doesn't know: nothing (the older rules apply), not a crash.
        Assert.Empty(Read($"{{\"format\":{OceanFacts.Format + 1},\"fish\":{{\"29766\":{row}}}}}"));
    }

    [Fact]
    public void A_row_on_a_route_this_build_does_not_know_is_skipped_and_flags_are_read_by_letter()
    {
        static string Row(string route, string flags) => $"{{\"route\":\"{route}\",\"stop\":\"Galadion\",\"flags\":\"{flags}\",\"spectral\":true,"
            + "\"times\":7,\"points\":94,\"dh\":[2,3],\"th\":[3,5],\"tug\":\"Strong\",\"hookset\":\"Powerful\",\"bites\":{\"29715\":[2,3]}}";
        using var doc = JsonDocument.Parse($"{{\"format\":1,\"fish\":{{\"1\":{Row("indigo", "MT")},\"2\":{Row("ruby", "IX")},"
                                           + $"\"3\":{Row("emerald", "")},\"4\":{Row("Ruby", "F")}}}}}");
        var facts = OceanFacts.Read(doc.RootElement);
        // An unknown route (or another spelling) is not read as Indigo: the row is skipped.
        Assert.Equal([1u, 2u], facts.Keys.Order());
        Assert.Equal(OceanRegion.Indigo, facts[1].Region);
        Assert.Equal(OceanRegion.Ruby, facts[2].Region);
        Assert.Equal(OceanFishFlags.Mooched | OceanFishFlags.StartsCurrent, facts[1].Flags);
        Assert.False(facts[1].NeedsIntuition);
        // An unknown letter is ignored, as before.
        Assert.Equal(OceanFishFlags.Intuition, facts[2].Flags);
        Assert.True(facts[2].NeedsIntuition);
        Assert.Equal(new OceanYield(2, 3), facts[1].DoubleHook);
        Assert.Equal(new OceanYield(3, 5), facts[1].TripleHook);
    }

    internal static System.Collections.Generic.IReadOnlyDictionary<uint, OceanFishFacts> Shipped()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Resource("oceanfish.json")));
        return OceanFacts.Read(doc.RootElement);
    }

    private static string Resource(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        foreach (var path in new[] { Path.Combine(dir.FullName, "Provenance", "Resources", name), Path.Combine(dir.FullName, "plugins", "Provenance", "Resources", name) })
            if (File.Exists(path)) return path;
        throw new FileNotFoundException($"Provenance/Resources/{name} wasn't found above " + AppContext.BaseDirectory);
    }
}
