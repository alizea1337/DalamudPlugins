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
        if (!Readable) return null;
        // Ignore layout whitespace in the game text, but keep the numeric field intact.
        var rating = prompt.AsSpan();
        foreach (var c in prefix)
        {
            rating = rating.TrimStart();
            if (rating.IsEmpty || rating[0] != c) return null;
            rating = rating[1..];
        }
        for (var i = suffix.Length - 1; i >= 0; i--)
        {
            rating = rating.TrimEnd();
            if (rating.IsEmpty || rating[^1] != suffix[i]) return null;
            rating = rating[..^1];
        }
        rating = rating.Trim();
        if (TryDigits(rating, out var value)) return value >= minimum;

        // A fish rating needs at most one thousands separator. Never strip arbitrary punctuation.
        if (rating.Length is < 5 or > 7 || rating[^4] is not (',' or '.' or ' ' or '\u00a0' or '\u202f')
            || !TryDigits(rating[..^4], out var thousands) || thousands == 0
            || !TryDigits(rating[^3..], out var units)) return null;
        return thousands * 1000 + units >= minimum;
    }

    private static bool TryDigits(ReadOnlySpan<char> digits, out int value)
        => int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static string Compact(string text) => new(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
}

/// <summary>One deadline for an unanswered catch. Only a ready, unrecognised question merits a warning.</summary>
internal sealed class CollectablePromptWait
{
    private DateTime? since;
    private bool warned;

    public (bool Warn, bool Expired) Observe(DateTime now, bool? recognised)
    {
        since ??= now;
        var warn = recognised == false && !warned;
        warned |= warn;
        return (warn, now - since > TimeSpan.FromSeconds(15));
    }

    public void Reset()
    {
        since = null;
        warned = false;
    }
}
