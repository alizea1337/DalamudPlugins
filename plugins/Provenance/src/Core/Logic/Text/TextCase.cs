namespace Provenance.Core.Logic.Text;

/// <summary>Casing for names read from the game's sheets, which write many English names in lower case.</summary>
public static class TextCase
{
    /// <summary>Each word starts with a capital ("little ladybug" to "Little Ladybug"); the rest is left as it is.</summary>
    public static string TitleWords(string text)
    {
        var words = text.Split(' ');
        for (var i = 0; i < words.Length; i++)
            if (words[i].Length > 0) words[i] = char.ToUpperInvariant(words[i][0]) + words[i][1..];
        return string.Join(' ', words);
    }

    /// <summary>Only the first letter becomes a capital ("kleiner Marienkäfer" to "Kleiner Marienkäfer").</summary>
    public static string FirstCapital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
