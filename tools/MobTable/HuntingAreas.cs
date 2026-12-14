using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lumina;
using Lumina.Excel.Sheets;

// dotnet run --project tools/MobTable -- --log <sqpack> <Teamcraft monsters.json> <Hunty monsters.json> <hunting.json>
// Sources and licences in plugins/Provenance/NOTICE.md. This table is independent of item drops.
internal static class HuntingAreas
{
    private sealed record Area(uint Zone, uint Location, string Place, uint Territory = 0, float X = 0, float Z = 0, int Level = 0,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Height = null);

    public static void Build(string sqpack, string sightings, string flags, string output)
    {
        using var game = new GameData(sqpack);
        var maps = game.GetExcelSheet<Map>() ?? throw new InvalidDataException("Map");
        var territories = game.GetExcelSheet<TerritoryType>() ?? throw new InvalidDataException("TerritoryType");
        var entries = game.GetExcelSheet<MonsterNote>() ?? throw new InvalidDataException("MonsterNote");
        var targets = new Dictionary<uint, MonsterNoteTarget>();
        foreach (var entry in entries)
            for (var index = 0; index < 4; index++)
                if (entry.Count[index] > 0 && entry.MonsterNoteTarget[index].ValueNullable is { } mark)
                    targets.TryAdd(mark.RowId, mark);
        using var tc = JsonDocument.Parse(File.ReadAllBytes(sightings));
        using var hunty = JsonDocument.Parse(File.ReadAllBytes(flags));
        var pins = hunty.RootElement.GetProperty("JobRanks").EnumerateObject()
            .SelectMany(log => log.Value.EnumerateArray()).SelectMany(rank => rank.GetProperty("Tasks").EnumerateArray())
            .SelectMany(row => row.GetProperty("Monsters").EnumerateArray())
            .ToLookup(m => m.GetProperty("Id").GetUInt32(), m => m.GetProperty("Locations"));
        var result = new SortedDictionary<uint, List<Area>>();
        foreach (var target in targets.Values)
        {
            var id = target.BNpcName.RowId;
            if (id == 0) continue;
            var areas = new List<Area>();
            for (var i = 0; i < 3; i++)
            {
                var zone = target.PlaceNameZone[i].RowId;
                var location = target.PlaceNameLocation[i].RowId;
                if (zone == 0) continue;
                // Dungeon entries name the surrounding open-world zone. Only use the matching dungeon marker.
                var pin = pins[id].SelectMany(row => row.EnumerateArray()).FirstOrDefault(p =>
                    territories.GetRowOrDefault(p.GetProperty("Terri").GetUInt32())?.PlaceName.RowId == zone);
                var hasPin = pin.ValueKind != JsonValueKind.Undefined;
                if (hasPin && pin.GetProperty("Zone").GetUInt32() != 0)
                {
                    if (territories.GetRowOrDefault(pin.GetProperty("Zone").GetUInt32())?.PlaceName.RowId == location)
                        areas.Add(new(zone, location, "Duty"));
                    continue;
                }
                var sighted = tc.RootElement.TryGetProperty(id.ToString(CultureInfo.InvariantCulture), out var mob) &&
                    mob.TryGetProperty("positions", out var positions) && positions.ValueKind == JsonValueKind.Array
                    ? positions.EnumerateArray().ToArray() : [];
                var mapId = hasPin ? pin.GetProperty("Map").GetUInt32() : sighted
                    .Select(p => p.GetProperty("map").GetUInt32())
                    .FirstOrDefault(m => maps.GetRowOrDefault(m)?.TerritoryType.ValueNullable?.PlaceName.RowId == zone);
                if (maps.GetRowOrDefault(mapId) is not { } map || map.SizeFactor == 0) continue;
                var territory = map.TerritoryType.RowId;
                if (territories.GetRowOrDefault(territory) is not { } t || t.TerritoryIntendedUse.RowId != 1 ||
                    t.PlaceName.RowId != zone || hasPin && territory != pin.GetProperty("Terri").GetUInt32()) continue;
                var local = sighted.Where(p => p.GetProperty("map").GetUInt32() == mapId && p.GetProperty("zoneid").GetUInt32() == zone).ToArray();
                var field = local.Where(p => p.GetProperty("fate").GetUInt32() == 0 &&
                    p.GetProperty("level").GetInt32() is > 0 and <= 100).ToArray();
                // A monster can have both regular and FATE spawns, even in the same place.
                var level = field.Length > 0 ? field.Max(p => p.GetProperty("level").GetInt32())
                    : hasPin ? FieldLevel(territory, location, id) : 0;
                if (level == 0 && local.Length > 0 && local.All(p => p.GetProperty("fate").GetUInt32() != 0))
                {
                    areas.Add(new(zone, location, "Fate"));
                    continue;
                }
                // An unverified flag still supports travel only. Never take coordinates from a FATE.
                if (!hasPin && field.Length == 0) continue;
                float x = field.Length == 0 ? pin.GetProperty("xCoord").GetSingle() : field[0].GetProperty("x").GetSingle();
                float y = field.Length == 0 ? pin.GetProperty("yCoord").GetSingle() : field[0].GetProperty("y").GetSingle();
                if (x < 1 || y < 1) continue;
                var wx = MathF.Round(World(x, map.SizeFactor, map.OffsetX), 1);
                var wz = MathF.Round(World(y, map.SizeFactor, map.OffsetY), 1);
                if (Math.Abs(wx) >= 1024 || Math.Abs(wz) >= 1024) continue;
                var area = new Area(zone, location, level > 0 ? "Field" : "Flag", territory, wx, wz, level);
                areas.Add(level > 0 ? Approach(id, area) : area);
            }
            if (areas.Count > 0)
                result.Add(id, areas);
        }
        foreach (var group in result.Values.SelectMany(a => a).GroupBy(a => a.Place))
            Console.WriteLine($"{group.Key} {group.Count()}");
        Console.WriteLine($"{result.Count} monsters with a location");
        Console.WriteLine($"{targets.Count} targets, {targets.Values.Count(t => !result.ContainsKey(t.BNpcName.RowId))} unmatched");
        File.WriteAllText(output, JsonSerializer.Serialize(result));
    }

    // NavLab walks from the local aetherytes. Match the original point too so a new sighting
    // never inherits the height of an old tunnel or an adjustment for a different position.
    private static Area Approach(uint npc, Area area)
        => (area.Territory, area.Location, npc, area.X, area.Z) switch
        {
            // From the nearest aetheryte a flat marker can send the hunter onto a cliff, under a
            // bridge or to the wrong end of a cave. These floors were reached on foot in NavLab.
            (134, 162, 404, -59.9f, -124.9f) => area with { Height = 26.7f },
            (135, 166, 117, 64.9f, 729.3f) => area with { Height = 57f },
            (135, 166, 399, 84.9f, 714.3f) => area with { Height = 56f },
            (135, 166, 409, -10f, 704.3f) => area with { Height = 42.4f },
            (138, 170, 13, 519.5f, 414.6f) => area with { Height = 3.3f },
            (138, 170, 394, 524.5f, 299.7f) => area with { Height = 25f },
            (138, 170, 400, 749.3f, 359.6f) => area with { Height = 50.1f },
            (138, 170, 410, 619.4f, 379.6f) => area with { Height = 26.2f },
            (138, 170, 420, 614.4f, 309.7f) => area with { Height = 43f },
            (139, 174, 380, -379.6f, 30f) => area with { Height = 38.8f },
            (140, 245, 217, -279.7f, -714.3f) => area with { Height = 15.3f },
            (140, 245, 227, -369.6f, -624.4f) => area with { Height = 17.7f },
            (140, 245, 278, -389.6f, -584.4f) => area with { Height = 24.4f },
            (140, 244, 298, -184.8f, -274.7f) => area with { Height = 15f },
            (140, 245, 309, -424.6f, -479.5f) => area with { Height = 23.6f },
            (140, 245, 635, -219.8f, -304.7f) => area with { Height = 15f },
            (140, 245, 636, -284.7f, -294.7f) => area with { Height = 15f },
            (141, 249, 292, 50f, -79.9f) => area with { Height = 29.5f },
            (145, 252, 272, 69.9f, 20f) => area with { Height = -4.7f },
            (145, 253, 275, 399.6f, 254.8f) => area with { Height = -20.9f },
            (145, 252, 301, 20f, -50f) => area with { Height = 2.2f },
            (145, 253, 634, 479.5f, 264.7f) => area with { Height = -6.7f },
            (148, 70, 10, -174.8f, -124.9f) => area with { Height = 4f },
            (148, 72, 131, -524.5f, -224.8f) => area with { Height = 23f },
            (153, 80, 45, 144.9f, 174.8f) => area with { Height = 31.3f },
            (153, 82, 112, 364.6f, 74.9f) => area with { Height = -3.8f },
            (155, 381, 658, 464.5f, -309.7f) => area with { Height = 249.5f },
            (155, 380, 660, 469.5f, 324.7f) => area with { Height = 233.2f },
            (156, 410, 793, 504.5f, -759.3f) => area with { Height = -4.4f },
            // The surface above U'Ghamaro Mines is on a different floor from the monsters.
            (180, 238, 1832, 99.9f, -719.3f) => area with { Height = 24f },
            (180, 238, 1833 or 1834 or 1835, 79.9f, -684.3f) => area with { Height = 24.8f },
            (180, 238, 1836, 25f, -774.2f) => area with { Height = 21.7f },
            // Walkable ground within the East Shroud spawn areas, clear of the rocks.
            (152, 74, 223, -74.9f, 174.8f) => area with { X = -69.9f, Z = 189.8f },
            (152, 76, 60, 524.5f, -74.9f) => area with { X = 539.5f, Z = -59.9f },
            // Baritine Croc. The first sighting is cut off, use the regular sighting at (4.0, 22.1).
            (155, 383, 1850, -949.1f, -30f) => area with { X = -874.1f, Z = 30f },
            _ => area,
        };

    // Regular spawns missing from the sightings. Keys are TerritoryType, PlaceNameLocation
    // and BNpcName from MonsterNoteTarget. See NOTICE.md for the level and map sources.
    private static int FieldLevel(uint territory, uint location, uint npc)
        => (territory, location, npc) switch
        {
            // Western La Noscea, the Isles of Umbra
            (138, 173, 1852) => 40,
            (138, 173, 1853) => 41,
            (138, 173, 1854) => 42,
            // Eastern Thanalan, Wellwick Wood
            (145, 252, 251) => 27,
            // Central Shroud
            (148, 68, 47 or 49) => 4,
            (148, 68, 197) => 7,
            (148, 68, 128) => 12,
            (148, 69, 196) => 6,
            (148, 69, 41 or 195) => 8,
            (148, 69, 21 or 43 or 56 or 120) => 9,
            (148, 70, 10 or 22) => 10,
            (148, 70, 13) => 11,
            (148, 70, 129) => 12,
            (148, 70, 20) => 13,
            (148, 70, 54) => 14,
            (148, 71, 221) => 30,
            (148, 71, 207 or 238) => 31,
            (148, 71, 48 or 236) => 32,
            (148, 71, 55 or 130) => 33,
            (148, 72, 91 or 131) => 43,
            // East Shroud
            (152, 73, 225) => 11,
            (152, 73, 39) => 12,
            (152, 73, 12 or 107) => 13,
            (152, 73, 14) => 14,
            (152, 74, 220) => 16,
            (152, 74, 223) => 17,
            (152, 74, 6 or 239 or 240 or 241) => 18,
            (152, 74, 7) => 19,
            (152, 74, 36 or 214 or 2157) => 21,
            (152, 75, 16 or 232) => 21,
            (152, 75, 229 or 230 or 231) => 23,
            (152, 75, 38 or 44 or 211) => 24,
            (152, 76, 222) => 40,
            (152, 76, 233) => 41,
            (152, 76, 58 or 59) => 42,
            (152, 76, 64 or 65 or 66) => 43,
            (152, 76, 60 or 61) => 44,
            (152, 76, 237) => 48,
            (152, 76, 33 or 53) => 49,
            (152, 77, 164 or 567) => 46,
            (152, 77, 67 or 68) => 47,
            (152, 77, 69 or 162 or 163 or 165 or 166) => 48,
            // North Shroud, Proud Creek
            (154, 86, 436) => 47,
            // Outer La Noscea
            (180, 175, 62) => 30,
            (180, 175, 106 or 365 or 398 or 407 or 412) => 34,
            (180, 176, 46) => 34,
            (180, 176, 371 or 375 or 377 or 562) => 44,
            (180, 176, 270) => 48,
            (180, 238, 1832 or 1833 or 1834 or 1835) => 48,
            (180, 238, 1836) => 49,
            _ => 0,
        };

    public static float World(float mapCoord, ushort sizeFactor, short offset)
    {
        var c = sizeFactor / 100f;
        return ((mapCoord - 1f) * c / 41f * 2048f - 1024f) / c - offset;
    }
}
