using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Diagnostics;

namespace Provenance.Core.Data;

/// <summary>
/// The tables shipped inside the plugin that tools built from the game's files (and others' data): for
/// <c>/prov selfcheck</c>, each one's game ids are checked against the live game data, and a table that has fallen
/// behind says which command rebuilds it (run from the repository's root; <c>&lt;sqpack&gt;</c> is the game's
/// <c>game\sqpack</c> folder). The modules check their own tables the same way.
/// </summary>
internal static class ShippedTables
{
    public const string VendorsFix = "cd tools/VendorTable; dotnet run -- <sqpack> <Teamcraft npcs.json> ../../plugins/Provenance/Resources/vendors.json; cd ../NavLab; dotnet run -c Release -- vendors ../../plugins/Provenance/Resources/vendors.json --write ../../plugins/Provenance/Resources/vendors.json";
    public const string NpcRolesFix = "cd tools/VendorTable; dotnet run -- <sqpack> <Teamcraft npcs.json> <scratch vendors.json> ../../plugins/Provenance/Resources/npcroles.json";
    public const string MobsFix = "cd tools/MobTable; dotnet run -- <sqpack> <Teamcraft drop-sources.json> <Teamcraft monsters.json> ../../plugins/Provenance/Resources/mobs.json";
    public const string GatherFix = "cd tools/GbrExport; dotnet run -p:GbrRoot=<GatherBuddyReborn clone> -- <sqpack> <GatherBuddyReborn clone> <AutoHook clone> ../../plugins/Provenance/Resources";
    public const string ReductionFix = "download Teamcraft's libs/data/src/lib/json/reduction.json and wrap it as {\"source\",\"generated\",\"reduction\"} in plugins/Provenance/Resources/reduction.json";
    public const string LinksFix = "cd tools/NavLab; dotnet run -c Release -- linktable";
    public const string BordersFix = "cd tools/NavLab; dotnet run -c Release -- borders";

    /// <summary>The ids a shipped table holds, read with <paramref name="read"/>; none when it is missing or unreadable.</summary>
    public static IReadOnlyCollection<uint> Ids(string file, Func<JsonElement, IEnumerable<uint>> read)
    {
        try
        {
            using var stream = typeof(ShippedTables).Assembly.GetManifestResourceStream("Provenance.Resources." + file);
            if (stream == null) return Array.Empty<uint>();
            using var doc = JsonDocument.Parse(stream);
            return read(doc.RootElement).ToHashSet();
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "Self-check: couldn't read {File}", file);
            return Array.Empty<uint>();
        }
    }

    /// <summary>The numeric keys of an object property: <c>{"vendors": {"1000102": …}}</c>.</summary>
    public static IEnumerable<uint> Keys(JsonElement root, string property)
        => root.GetProperty(property).EnumerateObject().Select(p => uint.TryParse(p.Name, out var id) ? id : 0).Where(id => id != 0);

    /// <summary>A number field of each entry of an array or object property: <c>{"warps": [{"warp": 131092}, …]}</c>.</summary>
    public static IEnumerable<uint> Field(JsonElement root, string property, string field)
    {
        var all = root.GetProperty(property);
        var entries = all.ValueKind == JsonValueKind.Array ? all.EnumerateArray() : all.EnumerateObject().Select(p => p.Value);
        foreach (var e in entries)
            if (e.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out var id) && id != 0)
                yield return id;
    }

    /// <summary>Whether a row is in the game's sheet.</summary>
    public static Func<uint, bool> In<T>() where T : struct, IExcelRow<T>
    {
        var sheet = Services.Data.GetExcelSheet<T>();
        return id => sheet.HasRow(id);
    }

    /// <summary>The core's own shipped tables.</summary>
    public static IEnumerable<CheckItem> Check()
    {
        yield return TableCheck.Ids("Vendors", "vendors.json", "vendor NPCs", Ids("vendors.json", r => Keys(r, "vendors")), In<ENpcBase>(),
            "buying from those vendors doesn't find them", VendorsFix);
        yield return TableCheck.Ids("Vendors", "vendors.json", "zones", Ids("vendors.json", r => r.GetProperty("vendors").EnumerateObject()
            .Select(p => p.Value[0].GetUInt32())), In<TerritoryType>(), "buying from those vendors doesn't find them", VendorsFix);
        var roleNpcs = Ids("npcroles.json", r => r.GetProperty("roles").EnumerateObject().SelectMany(role => role.Value.EnumerateObject())
            .SelectMany(zone => zone.Value.EnumerateArray().Select(n => n[0].GetUInt32())));
        yield return TableCheck.Ids("NPC roles", "npcroles.json", "NPCs", roleNpcs, In<ENpcBase>(), "the nearest mender or exchange isn't known", NpcRolesFix);
        yield return TableCheck.Ids("NPC roles", "npcroles.json", "zones", Ids("npcroles.json", r => r.GetProperty("roles").EnumerateObject()
            .SelectMany(role => role.Value.EnumerateObject()).Select(z => uint.Parse(z.Name))), In<TerritoryType>(), "the nearest mender or exchange isn't known", NpcRolesFix);
        yield return TableCheck.Ids("Monster drops", "mobs.json", "monsters", Ids("mobs.json", r => Keys(r, "mobs")), In<BNpcName>(),
            "those monsters aren't hunted", MobsFix);
        yield return TableCheck.Ids("Monster drops", "mobs.json", "drops", Ids("mobs.json", r => Keys(r, "items")), In<Item>(),
            "those drops aren't known", MobsFix);
        yield return TableCheck.Ids("Gathering", "nodes.json", "gathering points", Ids("nodes.json", r => Keys(r, "points")), In<GatheringPoint>(),
            "those nodes are searched for instead of walked to", GatherFix);
        yield return TableCheck.Ids("Fishing", "fish.json", "fish", Ids("fish.json", r => Keys(r, "fish")), In<Item>(),
            "the catch plan doesn't know those fish", GatherFix);
        yield return TableCheck.Ids("Fishing", "fishspots.json", "zones", Ids("fishspots.json", r => Field(r, "spots", "territory")), In<TerritoryType>(),
            "fishing spots in those zones aren't found", GatherFix);
        yield return TableCheck.Ids("Collectables for scrips", "reduction.json", "items", Ids("reduction.json", r => Keys(r, "reduction")), In<Item>(),
            "aetherial reduction doesn't know those items", ReductionFix);
        yield return TableCheck.Ids("Own navigation", "links.json", "warps", Ids("links.json", r => Field(r, "warps", "warp")), In<Warp>(),
            "own navigation doesn't use those lifts, ferries and doors", LinksFix);
        yield return TableCheck.Ids("Own navigation", "links.json", "zones", Ids("links.json", r => Field(r, "warps", "territory").Concat(Field(r, "networks", "territory"))),
            In<TerritoryType>(), "own navigation doesn't use the links in those zones", LinksFix);
        yield return TableCheck.Ids("Travel", "borders.json", "zones", Ids("borders.json", r => Field(r, "borders", "territory").Concat(Field(r, "borders", "to"))),
            In<TerritoryType>(), "trips don't walk across the zone lines of those zones", BordersFix);
    }
}
