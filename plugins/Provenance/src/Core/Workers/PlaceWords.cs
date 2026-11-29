using Provenance.Core.Logic.SavedPlaces;

namespace Provenance.Core.Workers;

/// <summary>How places are put into words: on the page, in the run's log, in the debug log.</summary>
internal static class PlaceWords
{
    /// <summary>A zone's name ("Limsa Lominsa Lower Decks", "Sinus Ardorum").</summary>
    public static string ZoneName(uint territory)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText() is { Length: > 0 } n
            ? n : "zone " + territory;

    /// <summary>The kind in words: "Inn room", "House", "Apartment", "Spot".</summary>
    public static string KindName(PlaceKind kind) => kind switch
    {
        PlaceKind.InnRoom => "Inn room",
        PlaceKind.House => "House",
        PlaceKind.Apartment => "Apartment",
        _ => "Spot",
    };

    /// <summary>What the page calls it: the name the player gave, else its kind.</summary>
    public static string Title(SavedPlace p) => p.Name.Trim().Length > 0 ? p.Name.Trim() : KindName(p.Kind);

    /// <summary>
    /// Where it is, for the run's log: the zone text, never the player's own name for it ("Inn room in Limsa Lominsa",
    /// "Mist, ward 5, plot 12 (free company house)", "Sinus Ardorum"). No world: the zone text has none.
    /// </summary>
    public static string Describe(SavedPlace p) => p.Zone.Length > 0 ? p.Zone : p.Territory != 0 ? ZoneName(p.Territory) : KindName(p.Kind).ToLowerInvariant();

    /// <summary>For the debug log: the kind and zone ids only.</summary>
    public static string Trace(SavedPlace p) => $"{p.Kind} #{p.Id} (zone {p.Territory}, district {p.District}, point {p.HasPoint}, radius {p.Radius:0.#})";
}
