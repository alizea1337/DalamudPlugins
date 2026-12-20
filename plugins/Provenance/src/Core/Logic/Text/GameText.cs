using System;
using System.Globalization;
using System.Text;

namespace Provenance.Core.Logic.Text;

/// <summary>The game's own texts made comparable: names and window texts read from the game against the sheet's.</summary>
public static class GameText
{
    /// <summary>A catch prompt or appraiser row gives one rating, with at most one thousands separator.</summary>
    public static int? Collectability(ReadOnlySpan<char> rating)
    {
        rating = rating.Trim();
        if (TryDigits(rating, out var value)) return value;
        if (rating.Length is < 5 or > 7 || rating[^4] is not (',' or '.' or ' ' or '\u00a0' or '\u202f')
            || !TryDigits(rating[..^4], out var thousands) || thousands == 0
            || !TryDigits(rating[^3..], out var units)) return null;
        return thousands * 1000 + units;

        static bool TryDigits(ReadOnlySpan<char> digits, out int value)
            => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>A text without the game's private-use glyphs (the HQ mark and the like) and soft hyphens, trimmed.</summary>
    public static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text)
            if (c != '­' && c is not (>= '' and <= '')) plain.Append(c);
        return plain.ToString().Trim();
    }
}
