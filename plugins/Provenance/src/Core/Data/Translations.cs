using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Dalamud.Game;
using Provenance.Core.Logic.Text;

namespace Provenance.Core.Data;

/// <summary>The German text table shipped with the plugin, and switching Provenance's text to the language picked.</summary>
internal static class Translations
{
    private static IReadOnlyDictionary<string, string>? german;

    /// <summary>Whether the game runs in German (Automatic then picks German).</summary>
    public static bool GameIsGerman => Services.ClientState.ClientLanguage == ClientLanguage.German;

    /// <summary>The German table (English text to German text), read once from the plugin.</summary>
    public static IReadOnlyDictionary<string, string> German
    {
        get
        {
            if (german != null) return german;
            try
            {
                using var stream = typeof(Translations).Assembly.GetManifestResourceStream("Provenance.Resources.Lang.de.json");
                german = stream == null ? new Dictionary<string, string>()
                    : JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new Dictionary<string, string>();
            }
            catch (JsonException error)
            {
                Services.Log.Error(error, "The German text table can't be read; Provenance shows English");
                german = new Dictionary<string, string>();
            }
            return german;
        }
    }

    /// <summary>Puts Provenance's text into the language the setting means now.</summary>
    public static void Apply(UiLanguage setting)
    {
        var language = Loc.Resolve(setting, GameIsGerman);
        Loc.Use(language, language == UiLanguage.German ? German : null);
    }
}
