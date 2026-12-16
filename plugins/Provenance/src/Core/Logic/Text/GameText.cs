using System.Text;

namespace Provenance.Core.Logic.Text;

/// <summary>The game's own texts made comparable: names and window texts read from the game against the sheet's.</summary>
public static class GameText
{
    /// <summary>A text without the game's private-use glyphs (the HQ mark and the like) and soft hyphens, trimmed.</summary>
    public static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text)
            if (c != '­' && c is not (>= '' and <= '')) plain.Append(c);
        return plain.ToString().Trim();
    }
}
