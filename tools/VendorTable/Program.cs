// Builds the vendor position table Provenance ships (Resources/vendors.json).
//
// NPC positions aren't in the game's Excel sheets for most vendors, and reading the zone layout
// files in game is unsafe (some crash Lumina's parser). Teamcraft (MIT) publishes NPC map positions;
// this tool keeps only NPCs that sell something (gil shops, and the scrip/token exchanges that sell
// master books and folklore tomes) and converts their map coordinates to world X/Z with each map's
// scale and offset.
//
// With a fourth argument it also writes the NPC role table (Resources/npcroles.json): per zone, the NPCs that
// repair gear, exchange scrips, exchange tomestones, appraise collectables or inspect resources, found from
// the game's own sheets (ENpcBase.ENpcData, CustomTalk, TopicSelect, PreHandler, SpecialShop, InclusionShop,
// CollectablesShop) and placed with the same Teamcraft positions.
//
// Usage: dotnet run -- <game sqpack folder> <teamcraft npcs.json> <output vendors.json> [<output npcroles.json>]
// npcs.json: https://raw.githubusercontent.com/ffxiv-teamcraft/ffxiv-teamcraft/staging/libs/data/src/lib/json/npcs.json
// Then run NavLab's `vendors <vendors.json> --write <vendors.json>`: it leaves out the vendors that stand only in festival
// layers (Teamcraft lists them, but they are there only during their festival).
using System.Globalization;
using System.Text.Json;
using Lumina;
using Lumina.Excel.Sheets;

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: VendorTable <sqpack> <npcs.json> <vendors.json>");
    return 1;
}

var game = new GameData(args[0], new LuminaOptions { DefaultExcelLanguage = Lumina.Data.Language.English });
var gilShops = game.GetSubrowExcelSheet<GilShopItem>()!.Where(r => r.Count > 0).Select(r => r.RowId).ToHashSet();
var exchanges = game.GetExcelSheet<SpecialShop>()!.Select(r => r.RowId)
    .Concat(game.GetExcelSheet<InclusionShop>()!.Select(r => r.RowId))
    .Concat(game.GetExcelSheet<CollectablesShop>()!.Select(r => r.RowId)).ToHashSet();
var customTalk = game.GetExcelSheet<CustomTalk>()!;
// Innkeepers: their menu leads to a warp into an inn room (territory use 2).
var innWarps = game.GetExcelSheet<Warp>()!
    .Where(w => game.GetExcelSheet<TerritoryType>()!.GetRowOrDefault(w.TerritoryType.RowId)?.TerritoryIntendedUse.RowId == 2)
    .Select(w => w.RowId).ToHashSet();
var topics = game.GetExcelSheet<TopicSelect>()!;
var pre = game.GetExcelSheet<PreHandler>()!;
var maps = game.GetExcelSheet<Map>()!;

bool SellsForGil(uint data, int depth)
{
    if (gilShops.Contains(data) || exchanges.Contains(data) || innWarps.Contains(data)) return true;
    if (depth > 2) return false;
    if (topics.GetRowOrDefault(data) is { } t) return t.Shop.Any(s => s.RowId != 0 && SellsForGil(s.RowId, depth + 1));
    if (pre.GetRowOrDefault(data) is { } p) return SellsForGil(p.Target.RowId, depth + 1);
    // Collectable appraisers hang off a custom talk script.
    if (customTalk.GetRowOrDefault(data) is { } c)
        return c.Script.Any(a => a.ScriptArg != 0 && exchanges.Contains(a.ScriptArg)) || exchanges.Contains(c.SpecialLinks.RowId);
    return false;
}

var vendors = game.GetExcelSheet<ENpcBase>()!
    .Where(n => n.ENpcData.Any(d => d.RowId != 0 && SellsForGil(d.RowId, 0)))
    .Select(n => n.RowId)
    .ToHashSet();

using var doc = JsonDocument.Parse(File.ReadAllBytes(args[1]));
var table = new SortedDictionary<uint, float[]>();
var every = new Dictionary<uint, float[]>();
foreach (var npc in doc.RootElement.EnumerateObject())
{
    if (!uint.TryParse(npc.Name, out var id)) continue;
    if (!npc.Value.TryGetProperty("position", out var pos) || pos.ValueKind != JsonValueKind.Object) continue;
    if (!pos.TryGetProperty("map", out var mapEl) || !mapEl.TryGetUInt32(out var mapId)) continue;
    if (maps.GetRowOrDefault(mapId) is not { } map || map.TerritoryType.RowId == 0) continue;
    var x = pos.GetProperty("x").GetSingle();
    var y = pos.GetProperty("y").GetSingle();
    var place = new[] { map.TerritoryType.RowId, World(x, map.SizeFactor, map.OffsetX), World(y, map.SizeFactor, map.OffsetY) };
    every[id] = place;
    if (vendors.Contains(id)) table[id] = place;
}

// Teamcraft's map positions for these two appraisers are off: the first one's is where the zone's layout file places it,
// the second one's is from GatherBuddy Reborn's vendor location overrides (Apache-2.0).
table[1003076] = new[] { 133f, 146.3f, -105f };
table[1003632] = new[] { 129f, -257f, 38f };

// Map coordinates (1..42 at scale 100) back to world units.
static float World(float mapCoord, ushort sizeFactor, short offset)
{
    var c = sizeFactor / 100f;
    return MathF.Round(((mapCoord - 1f) * c / 41f * 2048f - 1024f) / c - offset, 1);
}

var output = new
{
    source = "Teamcraft npcs.json (MIT, https://github.com/ffxiv-teamcraft/ffxiv-teamcraft), converted to world X/Z",
    generated = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    // npc id -> [territory id, world X, world Z]
    vendors = table.ToDictionary(kv => kv.Key.ToString(CultureInfo.InvariantCulture), kv => kv.Value),
};
File.WriteAllText(args[2], JsonSerializer.Serialize(output));
Console.WriteLine($"{vendors.Count} vendors and exchanges in the game data, {table.Count} with a position, written to {args[2]}");
if (args.Length > 3) WriteRoles(args[3]);
if (table.TryGetValue(1000999, out var check)) Console.WriteLine($"check: Soemrwyb (1000999) -> territory {check[0]}, X {check[1]}, Z {check[2]} (layout file: 128, -29, 198)");
return 0;

// NPC roles: what each NPC's menu entries lead to, followed through greetings, topic menus, custom talks and
// inclusion shops (the scrip exchanges are inclusion shops with one special shop per page).
void WriteRoles(string path)
{
    var customTalks = game.GetExcelSheet<CustomTalk>()!;
    var specials = game.GetExcelSheet<SpecialShop>()!;
    var inclusions = game.GetExcelSheet<InclusionShop>()!;
    var categories = game.GetExcelSheet<InclusionShopCategory>()!;
    var series = game.GetSubrowExcelSheet<InclusionShopSeries>()!;
    var collectables = game.GetExcelSheet<CollectablesShop>()!.Select(r => r.RowId).ToHashSet();
    var residents = game.GetExcelSheet<ENpcResident>()!;
    // Crafters' and gatherers' scrips (white, purple, orange). A special shop on a currency type (4 or 16)
    // names its cost by index: 2 and 4 are the crafters' and gatherers' scrip of its tier, 6 and 7 the orange.
    var scripItems = new HashSet<uint> { 25199, 25200, 33913, 33914, 41784, 41785 };
    var scripIndexes = new HashSet<uint> { 2, 4, 6, 7 };

    IEnumerable<uint> Reach(uint id, int depth)
    {
        if (id == 0 || depth > 3) yield break;
        yield return id;
        if (topics.GetRowOrDefault(id) is { } t)
            foreach (var s in t.Shop) foreach (var r in Reach(s.RowId, depth + 1)) yield return r;
        if (pre.GetRowOrDefault(id) is { } p)
            foreach (var r in Reach(p.Target.RowId, depth + 1)) yield return r;
        if (customTalks.GetRowOrDefault(id) is { } c)
        {
            foreach (var a in c.Script) foreach (var r in Reach(a.ScriptArg, depth + 1)) yield return r;
            foreach (var r in Reach(c.SpecialLinks.RowId, depth + 1)) yield return r;
        }
        if (inclusions.GetRowOrDefault(id) is { } inc)
            foreach (var page in inc.Category)
                if (categories.GetRowOrDefault(page.RowId) is { } cat && cat.InclusionShopSeries.RowId is var sid && sid != 0 && series.HasRow(sid))
                    foreach (var sub in series.GetRow(sid)) foreach (var r in Reach(sub.SpecialShop.RowId, depth + 1)) yield return r;
    }

    bool IsScripShop(uint special) =>
        specials.GetRowOrDefault(special) is { } s && s.Item.Any(i => i.ItemCosts.Any(c => c.ItemCost.RowId != 0
            && (s.UseCurrencyType is 4 or 16 ? scripIndexes.Contains(c.ItemCost.RowId) : scripItems.Contains(c.ItemCost.RowId))));

    IEnumerable<string> Roles(ENpcBase npc)
    {
        var reached = npc.ENpcData.SelectMany(d => Reach(d.RowId, 0)).ToHashSet();
        var talks = reached.Select(r => customTalks.GetRowOrDefault(r)?.Name.ExtractText() ?? "").ToList();
        if (talks.Any(n => n.StartsWith("CmnDefNpcRepair", StringComparison.Ordinal))) yield return "mender";
        if (reached.Any(IsScripShop)) yield return "scrip";
        if (reached.Any(r => specials.GetRowOrDefault(r) is { } s && s.Name.ExtractText().Contains("Tomestone", StringComparison.Ordinal))) yield return "tomestone";
        if (reached.Any(collectables.Contains)) yield return "appraiser";
        // Hundreds of CustomTalk rows exist; the resource inspector of Eulmore's/Crystarium's restoration is the one named for inspecting.
        if (talks.Any(n => n.Contains("Inspection", StringComparison.Ordinal))) yield return "inspector";
    }

    // role -> zone -> [npc, x, z]
    var roles = new SortedDictionary<string, SortedDictionary<string, List<float[]>>>();
    var unplaced = new SortedDictionary<string, int>();
    foreach (var npc in game.GetExcelSheet<ENpcBase>()!)
        foreach (var role in Roles(npc))
        {
            if (!every.TryGetValue(npc.RowId, out var place)) { unplaced[role] = unplaced.GetValueOrDefault(role) + 1; continue; }
            if (!roles.TryGetValue(role, out var zones)) roles[role] = zones = new();
            var key = ((uint)place[0]).ToString(CultureInfo.InvariantCulture);
            if (!zones.TryGetValue(key, out var list)) zones[key] = list = new();
            list.Add(new[] { npc.RowId, place[1], place[2] });
        }
    foreach (var (role, zones) in roles)
        Console.WriteLine($"role {role}: {zones.Sum(z => z.Value.Count)} NPCs in {zones.Count} zones, {unplaced.GetValueOrDefault(role)} without a position");
    foreach (var (role, zones) in roles)
        if (role != "mender")
            foreach (var (zone, list) in zones)
                Console.WriteLine($"  {role} zone {zone}: " + string.Join(", ", list.Select(l => $"{(uint)l[0]} {residents.GetRowOrDefault((uint)l[0])?.Singular.ExtractText()}")));
    var rolesOut = new
    {
        source = "game sheets (ENpcBase, CustomTalk, SpecialShop, InclusionShop, CollectablesShop) placed with Teamcraft npcs.json (MIT), converted to world X/Z",
        generated = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        // role -> zone id -> [[npc id, world X, world Z], ...]
        roles = roles.ToDictionary(r => r.Key, r => r.Value.ToDictionary(z => z.Key, z => z.Value.OrderBy(n => n[0]).ToList())),
    };
    File.WriteAllText(path, JsonSerializer.Serialize(rolesOut));
}
