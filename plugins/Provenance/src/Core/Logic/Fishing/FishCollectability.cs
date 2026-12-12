using System;
using System.Globalization;
using System.Linq;

namespace Provenance.Core.Logic.Fishing;

/// <summary>The game's collectable question, split at its numeric collectability argument.</summary>
internal sealed class FishCollectability(string before, string after)
{
    private readonly string prefix = Compact(before);
    private readonly string suffix = Compact(after);

    public bool? Keep(string prompt, int minimum)
    {
        var text = Compact(prompt);
        if (prefix.Length == 0 || suffix.Length == 0 || text.Length <= prefix.Length + suffix.Length
            || !text.StartsWith(prefix, StringComparison.Ordinal) || !text.EndsWith(suffix, StringComparison.Ordinal)) return null;
        var rating = text.AsSpan(prefix.Length, text.Length - prefix.Length - suffix.Length);
        return int.TryParse(rating, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value >= minimum : null;
    }

    private static string Compact(string text) => new(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
}
