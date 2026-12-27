using MitReminder.Logic;

namespace MitReminder.UI;

internal static partial class Kit
{
    public static bool German { get; set; }
    public static string L(string english, string german) => German ? german : english;

    // Translate display values only. Profile fields, imported values and event names keep their identity.
    private static readonly Dictionary<string, string> ActionNames =
        Actions.All.GroupBy(a => a.Name).ToDictionary(g => g.Key, g => g.First().De);

    public static string DisplayTerm(string key) => !German ? key : key switch
    {
        "Action" => "Aktion", "Offset (s)" => "Versatz (s)", "Warn (s)" => "Vorlauf (s)",
        "Target" => "Ziel", "Also covers" => "Deckt auch ab", "Choose action" => "Aktion wählen",
        "Choose position" => "Platz wählen", "Choose target" => "Ziel wählen", "Unassigned" => "Offen",
        "Magic" or "magical" => "Magisch", "Physical" or "physical" => "Physisch",
        "Mixed" or "mixed" => "Gemischt", "Untyped" or "untyped" => "Ohne Typ",
        "Unknown" or "unknown" => "Unbekannt", "none" => "Keine",
        "cast" => "Cast", "preparation" => "Vorbereitung", "custom" => "Eigener Marker",
        "raidwide" => "Raidweit", "tankbuster" => "Tankbuster", "conditional-tankbuster" => "Bedingter Tankbuster",
        "stack" => "Stack", "spread" => "Spread", "other" => "Sonstiges", "aoe" => "AoE", "single" => "Einzelziel",
        _ => ActionNames.GetValueOrDefault(key, key)
    };
}
