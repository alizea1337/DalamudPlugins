namespace TableUI.Logic;

/// <summary>Numbers read from the game's texts, and what of a text the result probe may log.</summary>
internal static class Readout
{
    /// <summary>A text that is a whole number only (a sign, groups of three split by a comma, dot or space); else null.</summary>
    public static int? Number(string shown)
    {
        var text = shown.Trim().Replace('−', '-');
        if (text.Length == 0) return null;
        bool negative = text[0] == '-';
        if (text[0] is '-' or '+') text = text[1..];
        var groups = text.Split([',', '.', ' ', ' ', ' ']);
        if (groups.Any(g => g.Length == 0 || !g.All(char.IsAsciiDigit))) return null;
        if (groups.Length > 1 && (groups[0].Length > 3 || groups.Skip(1).Any(g => g.Length != 3))) return null;
        var digits = string.Concat(groups);
        if (digits.Length > 9) return null;
        int value = int.Parse(digits);
        return negative ? -value : value;
    }

    /// <summary>
    /// The number after a sheet label whose number is a payload the plain text leaves out ("Rtg: "), compared without
    /// case; null when the text does not start with the label or no number follows.
    /// </summary>
    public static int? Labelled(string shown, string label)
    {
        var words = label.Trim();
        if (words.Length == 0 || !shown.TrimStart().StartsWith(words, StringComparison.OrdinalIgnoreCase)) return null;
        return Number(shown.TrimStart()[words.Length..]);
    }

    /// <summary>
    /// What a probe line is compared by to tell a change: each "#path=text@x,y; " entry without its screen place, a
    /// countdown ("0:12") as "m:ss", and the entries at <paramref name="skip"/> paths (a clock that always changes) left out.
    /// </summary>
    public static string ProbeKey(string seen, params string[] skip)
    {
        var key = System.Text.RegularExpressions.Regex.Replace(seen, @"#([^=;]+)=(.*?)@-?\d+,-?\d+; ",
            m => Array.IndexOf(skip, m.Groups[1].Value) >= 0 ? "" : $"#{m.Groups[1].Value}={m.Groups[2].Value}; ",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return System.Text.RegularExpressions.Regex.Replace(key, @"\d+:\d\d", "m:ss");
    }

    private static string Letters(string text) => new(text.Where(char.IsLetter).ToArray());

    /// <summary>The letters of the game's own labels, for <see cref="Safe"/>.</summary>
    public static HashSet<string> Labels(IEnumerable<string> labels) =>
        labels.Select(Letters).Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What the probe may log of a shown text: the text when it is only numbers and marks, or a game label with numbers;
    /// otherwise only its length, so no name is ever written.
    /// </summary>
    public static string Safe(string shown, HashSet<string> labels)
    {
        var letters = Letters(shown);
        return shown.Length <= 80 && (letters.Length == 0 || labels.Contains(letters)) ? shown : $"(text, {shown.Length} chars)";
    }
}
