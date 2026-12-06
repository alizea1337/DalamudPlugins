using System.Text.Json;

namespace Provenance.Core.Logic.Updates;

/// <summary>One plugin's line in the repository feed (repo.json): its released version and that release's notes.</summary>
public sealed record FeedEntry(string Version, string Changelog)
{
    /// <summary>
    /// The entry for <paramref name="internalName"/>, or null when the text isn't a feed or lacks the plugin (an error
    /// page from the server, a cut-off download). The notes come with plain line ends and no trailing blank lines.
    /// </summary>
    public static FeedEntry? Read(string json, string internalName)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            foreach (var p in doc.RootElement.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Object) continue;
                if (!p.TryGetProperty("InternalName", out var name) || name.ValueKind != JsonValueKind.String || name.GetString() != internalName) continue;
                if (!p.TryGetProperty("AssemblyVersion", out var version) || version.ValueKind != JsonValueKind.String) return null;
                var notes = p.TryGetProperty("Changelog", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
                return new FeedEntry(version.GetString()!, notes.Replace("\r\n", "\n").Trim());
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
