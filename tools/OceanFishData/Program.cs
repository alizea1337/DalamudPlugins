// Builds the Ocean Fishing table Provenance ships (Resources/oceanfish.json) from the community "Ocean Fishing Data" sheet
// by Tyo'to Tayuun, as published by the Ocean Fishing Tracker (ffxiv.oceanfishing.boats). Only data is written.
//
// Per fish (item id): the bite window in seconds after the cast for each bait it bites on (Cast-macro timings over
// 200-500 bites), the Double and Triple Hook yields, the tug and hookset, the base points, the spectral-current times,
// the sheet's flags (T starts a current, I needs Fisher's Intuition, M is mooched, F is fabled) and the route (indigo/ruby).
//
// Sources (download them next to each other, then run):
//   https://ffxiv.oceanfishing.boats/fishdata/indigo-EN.csv
//   https://ffxiv.oceanfishing.boats/fishdata/ruby-EN.csv
//   sheet: https://docs.google.com/spreadsheets/d/1R0Nt8Ye7EAQtU8CXF1XRRj67iaFpUk1BXeDgt6abxsQ/
//
// Usage: dotnet run -- <game sqpack folder> <indigo-EN.csv> <ruby-EN.csv> <output oceanfish.json> [yyyy-MM-dd]
// Fish and bait names are joined to item ids with the game's English Item sheet; a row that doesn't match stops the tool.
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lumina;
using Lumina.Excel.Sheets;

if (args.Length < 4)
{
    Console.Error.WriteLine("usage: OceanFishData <sqpack> <indigo-EN.csv> <ruby-EN.csv> <oceanfish.json> [yyyy-MM-dd]");
    return 1;
}
var generated = args.Length > 4 ? args[4] : DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
var game = new GameData(args[0], new LuminaOptions { DefaultExcelLanguage = Lumina.Data.Language.English });
var items = game.GetExcelSheet<Item>()!;
var oceanFish = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
foreach (var f in game.GetExcelSheet<FishParameter>()!)
    if (f.OceanStars > 0 && f.Item.RowId is > 0 and < 1_000_000 && items.GetRowOrDefault(f.Item.RowId) is { } item)
        oceanFish.TryAdd(item.Name.ExtractText(), f.Item.RowId);
var baits = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
foreach (var item in items)
    if (item.ItemUICategory.ValueNullable?.Name.ExtractText() == "Fishing Tackle")
        baits.TryAdd(item.Name.ExtractText(), item.RowId);

// The sheet's plain bait columns, by the bait's English name.
var plainBaits = new (string Column, string Bait)[]
{
    ("BaitRagworm", "Ragworm"), ("BaitKrill", "Krill"), ("BaitPlumpWorm", "Plump Worm"), ("BaitVersatileLure", "Versatile Lure"),
};
var fish = new SortedDictionary<uint, object>();
var problems = new List<string>();
foreach (var (route, path) in new[] { ("indigo", args[1]), ("ruby", args[2]) })
{
    var rows = Csv(File.ReadAllText(path, Encoding.UTF8));
    var header = rows[0];
    int Col(string name) => Array.IndexOf(header, name) is var i and >= 0 ? i : throw new InvalidDataException($"{path}: no column {name}");
    foreach (var row in rows.Skip(1).Where(r => r.Length >= header.Length && r[Col("Fish")].Length > 0))
    {
        string Cell(string name) => row[Col(name)].Trim();
        var raw = Cell("Fish");
        var flags = string.Concat(Regex.Matches(raw, "([A-Z])!").Select(m => m.Groups[1].Value));
        var name = Regex.Replace(raw, "^(?:[A-Z]!)+", "").Trim();
        if (!oceanFish.TryGetValue(name, out var id)) { problems.Add($"{route}: fish \"{name}\" has no item"); continue; }
        var bites = new SortedDictionary<uint, double[]>();
        foreach (var (column, bait) in plainBaits)
            if (Range(Cell(column)) is { } r) bites[baits[bait]] = r;
        // BaitSpecialType appears twice in the Indigo header (the second is the translation): the first one names the bait.
        if (Range(Cell("BaitSpecial")) is { } special)
        {
            var type = row[Col("BaitSpecialType")].Trim();
            if (baits.TryGetValue(type, out var baitId)) bites[baitId] = special;
            else problems.Add($"{route}: special bait \"{type}\" of {name} has no item");
        }
        var times = (Cell("TimeFrameSunset") == "Yes" ? 1 : 0) | (Cell("TimeFrameNight") == "Yes" ? 2 : 0) | (Cell("TimeFrameDay") == "Yes" ? 4 : 0);
        var spectral = Cell("TimeFrameDay").Length + Cell("TimeFrameSunset").Length + Cell("TimeFrameNight").Length > 0;
        fish[id] = new
        {
            route,
            stop = Cell("Stop"),
            flags,
            spectral,
            times,
            points = int.Parse(Cell("Points"), CultureInfo.InvariantCulture),
            dh = Yield(Cell("DH")),
            th = Yield(Cell("TH")),
            tug = Cell("Bite") switch { "!" => "Weak", "!!" => "Strong", "!!!" => "Legendary", var t => throw new InvalidDataException($"{name}: tug {t}") },
            hookset = Cell("Hookset") switch { "Precision" => "Precise", "Powerful" => "Powerful", var h => throw new InvalidDataException($"{name}: hookset {h}") },
            bites = bites.ToDictionary(kv => kv.Key.ToString(CultureInfo.InvariantCulture), kv => kv.Value),
        };
    }
}
if (problems.Count > 0)
{
    foreach (var p in problems) Console.Error.WriteLine(p);
    return 2;
}
// "format" is the table's shape (Provenance's OceanFacts.Format): bump it, and the reader, when the shape changes.
var output = new
{
    format = 1,
    source = "Ocean Fishing Data by Tyo'to Tayuun (https://docs.google.com/spreadsheets/d/1R0Nt8Ye7EAQtU8CXF1XRRj67iaFpUk1BXeDgt6abxsQ/), "
             + "from the Ocean Fishing Tracker's CSVs (https://ffxiv.oceanfishing.boats/fishdata/indigo-EN.csv, ruby-EN.csv), read by tools/OceanFishData",
    generated,
    fish = fish.ToDictionary(kv => kv.Key.ToString(CultureInfo.InvariantCulture), kv => kv.Value),
};
File.WriteAllText(args[3], JsonSerializer.Serialize(output) + "\n");
Console.WriteLine($"{fish.Count} fish written to {args[3]}");
return 0;

// "4 - 8" or "6.5" -> [from, until] in seconds; blank -> null.
static double[]? Range(string cell)
{
    var numbers = Regex.Matches(cell, @"\d+(?:\.\d+)?").Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
    return numbers.Length == 0 ? null : [numbers[0], numbers[^1]];
}

// "3 - 4" or "2" -> [lowest, highest] fish per hook.
static int[] Yield(string cell)
{
    var numbers = Regex.Matches(cell, @"\d+").Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
    return numbers.Length == 0 ? [1, 1] : [numbers[0], numbers[^1]];
}

// RFC 4180 rows: quoted cells may hold commas, doubled quotes and line breaks.
static List<string[]> Csv(string text)
{
    var rows = new List<string[]>();
    var row = new List<string>();
    var cell = new StringBuilder();
    var quoted = false;
    for (var i = 0; i < text.Length; i++)
    {
        var c = text[i];
        if (quoted)
        {
            if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
            else if (c == '"') quoted = false;
            else cell.Append(c);
            continue;
        }
        switch (c)
        {
            case '"': quoted = true; break;
            case ',': row.Add(cell.ToString()); cell.Clear(); break;
            case '\r': break;
            case '\n': row.Add(cell.ToString()); cell.Clear(); rows.Add(row.ToArray()); row.Clear(); break;
            default: cell.Append(c); break;
        }
    }
    if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row.ToArray()); }
    return rows;
}
