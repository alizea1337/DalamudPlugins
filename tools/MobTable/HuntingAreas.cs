using System.Globalization;
using System.Text.Json;
using Lumina;
using Lumina.Excel.Sheets;

// dotnet run --project tools/MobTable -- --log <sqpack> <Teamcraft monsters.json> <Hunty monsters.json> <hunting.json>
// Sources and licences in plugins/Provenance/NOTICE.md. This table is independent of item drops.
internal static class HuntingAreas
{
    private sealed record Area(uint Zone, uint Location, string Place, uint Territory = 0, float X = 0, float Z = 0, int Level = 0);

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
                if (field.Length == 0 && (local.Length > 0 ? local : sighted) is { Length: > 0 } known &&
                    known.All(p => p.GetProperty("fate").GetUInt32() != 0))
                {
                    areas.Add(new(zone, location, "Fate"));
                    continue;
                }
                // A flag without a level-verified sighting supports travel only. For several sightings use the highest level.
                if (!hasPin && field.Length == 0) continue;
                float x = field.Length == 0 ? pin.GetProperty("xCoord").GetSingle() : field[0].GetProperty("x").GetSingle();
                float y = field.Length == 0 ? pin.GetProperty("yCoord").GetSingle() : field[0].GetProperty("y").GetSingle();
                if (x < 1 || y < 1) continue;
                var wx = MathF.Round(World(x, map.SizeFactor, map.OffsetX), 1);
                var wz = MathF.Round(World(y, map.SizeFactor, map.OffsetY), 1);
                if (Math.Abs(wx) >= 1024 || Math.Abs(wz) >= 1024) continue;
                areas.Add(new(zone, location, field.Length > 0 ? "Field" : "Flag", territory, wx, wz,
                    field.Length > 0 ? field.Max(p => p.GetProperty("level").GetInt32()) : 0));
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

    public static float World(float mapCoord, ushort sizeFactor, short offset)
    {
        var c = sizeFactor / 100f;
        return ((mapCoord - 1f) * c / 41f * 2048f - 1024f) / c - offset;
    }
}
