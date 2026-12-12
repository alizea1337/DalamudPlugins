using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Provenance.Core.Logic.Fishing;

/// <summary>The game's collectable question, split at its numeric collectability argument.</summary>
internal sealed class FishCollectability(string before, string after)
{
    private readonly string prefix = Compact(before);
    private readonly string suffix = Compact(after);

    public bool Readable => prefix.Length > 0 || suffix.Length > 0;

    // Ordinary fishing has no rating threshold. Use the same game-text fragment as before.
    public static bool OrdinaryQuestion(string fragment, string prompt)
    {
        var known = Compact(fragment);
        return known.Length >= 6 && Compact(prompt).Contains(known, StringComparison.Ordinal);
    }

    /// <summary>The dialog gives a rating, but no verified fish identity. A zero protects ordinary by-catch.</summary>
    public static int SpotMinimum(IEnumerable<int> minimums) => Math.Max(0, minimums.DefaultIfEmpty(0).Min());

    public bool? Keep(string prompt, int minimum)
    {
        var text = Compact(prompt);
        if (!Readable || text.Length <= prefix.Length + suffix.Length
            || !text.StartsWith(prefix, StringComparison.Ordinal) || !text.EndsWith(suffix, StringComparison.Ordinal)) return null;
        var rating = text.AsSpan(prefix.Length, text.Length - prefix.Length - suffix.Length);
        return int.TryParse(rating, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value >= minimum : null;
    }

    private static string Compact(string text) => new(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
}
