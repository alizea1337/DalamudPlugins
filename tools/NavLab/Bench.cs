using System.Text.Json;
using Lumina;
using Lumina.Data;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;

namespace NavLab;

/// <summary>Something the person at the keyboard got wrong or the PC lacks: shown as one line, no stack trace.</summary>
public sealed class BenchException(string message) : Exception(message);

/// <summary>A zone as the bench lists it.</summary>
/// <param name="Use">What the game says the territory is for (its <c>TerritoryIntendedUse</c> row).</param>
/// <param name="Bg">The background it shows, e.g. <c>ffxiv/sea_s1/twn/s1t2/level/s1t2</c>; several territories may share one.</param>
public readonly record struct ZoneInfo(uint Territory, string Name, uint Use, string Bg);

/// <summary>What every command works with: the installed game's data, and zones loaded from it.</summary>
public sealed class Bench
{
    /// <summary>
    /// The uses of a territory a player walks about in outside duties: towns, the open world, inns, housing
    /// districts, the Firmament, the Gold Saucer, Eureka, the Diadem, Bozja, Island Sanctuary, Cosmic Exploration
    /// and the Occult Crescent.
    /// </summary>
    public static readonly IReadOnlyDictionary<uint, string> WalkableUses = new SortedDictionary<uint, string>
    {
        [0] = "town", [1] = "open world", [2] = "inn", [13] = "housing district", [21] = "Firmament", [23] = "Gold Saucer",
        [41] = "Eureka", [47] = "Diadem", [48] = "Bozja", [49] = "Island Sanctuary", [60] = "Cosmic Exploration", [61] = "Occult Crescent",
    };

    private readonly Lazy<GameData> game;
    private readonly Lazy<string> sqpack;

    public Bench(string? gameFolder)
    {
        sqpack = new(() => FindGame(gameFolder));
        game = new(() => new GameData(Sqpack, new LuminaOptions { DefaultExcelLanguage = Language.English, PanicOnSheetChecksumMismatch = false }));
    }

    /// <summary>The <c>sqpack</c> folder the data comes from.</summary>
    public string Sqpack => sqpack.Value;

    /// <summary>Lumina over the installed game: sheets and raw files. Read-only.</summary>
    public GameData Game => game.Value;

    /// <summary>Everything solid in a zone, from the files alone.</summary>
    public ZoneScene Load(uint territory, ZoneOptions? options = null) => LoadZone(territory, options).Scene;

    /// <summary>The same with the loader's own account: what it read, what it left out and why.</summary>
    public OfflineZone LoadZone(uint territory, ZoneOptions? options = null) => OfflineZone.Load(Game, territory, options);

    /// <summary>One territory, or null when there is none with that number or it has no background.</summary>
    public ZoneInfo? Zone(uint territory)
    {
        if (Game.GetExcelSheet<TerritoryType>()!.GetRowOrDefault(territory) is not { } row) return null;
        var bg = row.Bg.ExtractText();
        return bg.Length == 0 ? null : new ZoneInfo(row.RowId, row.PlaceName.ValueNullable?.Name.ExtractText() ?? "", row.TerritoryIntendedUse.RowId, bg);
    }

    /// <summary>
    /// The zones a player can walk in outside duties (<see cref="WalkableUses"/>), each background once: where
    /// several territories show the same one, the lowest number stands for all.
    /// </summary>
    public IReadOnlyList<ZoneInfo> Zones()
    {
        var seen = new HashSet<string>();
        var zones = new List<ZoneInfo>();
        foreach (var row in Game.GetExcelSheet<TerritoryType>()!)
        {
            if (!WalkableUses.ContainsKey(row.TerritoryIntendedUse.RowId)) continue;
            if (Zone(row.RowId) is { } zone && seen.Add(zone.Bg)) zones.Add(zone);
        }
        return zones;
    }

    /// <summary>A territory named on the command line, or an error that says what is wrong with it.</summary>
    public ZoneInfo Need(string territory)
    {
        if (!uint.TryParse(territory, out var id)) throw new BenchException($"\"{territory}\" is not a territory number (navlab zones lists them).");
        return Zone(id) ?? throw new BenchException($"Territory {id} doesn't exist or has no background.");
    }

    /// <summary>
    /// The game's <c>sqpack</c> folder: the one given, else the <c>NAVLAB_SQPACK</c> variable, else the install
    /// XIVLauncher starts (its <c>launcherConfigV3.json</c>).
    /// </summary>
    public static string FindGame(string? given)
    {
        var named = given ?? Environment.GetEnvironmentVariable("NAVLAB_SQPACK");
        if (!string.IsNullOrWhiteSpace(named))
            return Directory.Exists(named) ? named : throw new BenchException($"No folder \"{named}\".");

        var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "launcherConfigV3.json");
        if (File.Exists(config))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(config));
            if (doc.RootElement.TryGetProperty("GamePath", out var path) && path.GetString() is { Length: > 0 } root)
            {
                var sqpack = Path.Combine(root, "game", "sqpack");
                if (Directory.Exists(sqpack)) return sqpack;
            }
        }
        throw new BenchException("The game was not found. Name its sqpack folder: --game \"<install>\\game\\sqpack\".");
    }
}
