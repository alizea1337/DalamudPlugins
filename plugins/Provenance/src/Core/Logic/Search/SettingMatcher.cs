using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Search;

/// <summary>One thing the settings search can find: a setting, or a page.</summary>
/// <param name="Name">What it's called where it's drawn ("Buy bait", or the page's title).</param>
/// <param name="Text">Its short explanation, the line under it.</param>
/// <param name="Page">A page of the sidebar: it ranks above a setting that matches as well.</param>
public sealed record SearchEntry(string Name, string Text = "", bool Page = false);

/// <summary>A run of characters in a name or an explanation that matched the search.</summary>
public readonly record struct Highlight(int Start, int Length);

/// <summary>A found entry, where it stands in the list searched, and the parts of it that matched.</summary>
public sealed record SearchHit(int Index, SearchEntry Entry, IReadOnlyList<Highlight> InName, IReadOnlyList<Highlight> InText);

/// <summary>
/// Matching and ranking for the search box in the sidebar. Every word typed has to turn up in an entry's name or its
/// explanation, in any order: as a whole word, the start of one, inside a longer one, or with a small typo.
/// </summary>
public static class SettingMatcher
{
    /// <summary>A word found in the explanation counts this much of one found in the name.</summary>
    private const float TextWeight = 0.4f;

    /// <summary>What a page gets over a setting that matches as well (more than a whole word over its start).</summary>
    private const float PageBonus = 0.15f;

    /// <summary>The entries that match <paramref name="query"/>, best first, at most <paramref name="max"/>.</summary>
    public static IReadOnlyList<SearchHit> Find(string query, IReadOnlyList<SearchEntry> entries, int max = 8)
    {
        var words = Words(query).Select(w => query.Substring(w.Start, w.Length).ToLowerInvariant()).Distinct().ToList();
        if (words.Count == 0) return Array.Empty<SearchHit>();
        var hits = new List<(SearchHit Hit, int Tier, float Score)>();
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var name = Tokens(entry.Name);
            var text = Tokens(entry.Text);
            var inName = new List<Highlight>();
            var inText = new List<Highlight>();
            var score = 0f;
            var all = true;
            foreach (var word in words)
            {
                if (Best(word, name) is { } n) { inName.Add(n.Mark); score += n.Score; }
                else if (Best(word, text) is { } t) { inText.Add(t.Mark); score += TextWeight * t.Score; }
                else { all = false; break; }
            }
            if (!all) continue;
            if (entry.Page) score += PageBonus;
            // Every word in the name, then some of them, then the explanation alone.
            var tier = inText.Count == 0 ? 2 : inName.Count > 0 ? 1 : 0;
            hits.Add((new SearchHit(i, entry, Sorted(inName), Sorted(inText)), tier, score));
        }
        return hits.OrderByDescending(h => h.Tier).ThenByDescending(h => h.Score).ThenBy(h => h.Hit.Index)
            .Take(max).Select(h => h.Hit).ToList();
    }

    /// <summary>
    /// An explanation shown under a result: from the start when its first match is within <paramref name="lead"/>
    /// characters of it, else from the first word that starts no more than that before the match, after an ellipsis.
    /// The marks move with it; any before the cut are dropped.
    /// </summary>
    public static (string Text, IReadOnlyList<Highlight> Marks) Snippet(string text, IReadOnlyList<Highlight> marks, int lead = 24)
    {
        if (marks.Count == 0 || marks.Min(m => m.Start) <= lead) return (text, marks);
        var first = marks.Min(m => m.Start);
        var from = Words(text).First(w => w.Start >= first - lead).Start;
        const string dots = "…";
        var shift = dots.Length - from;
        return (dots + text[from..], marks.Where(m => m.Start >= from).Select(m => new Highlight(m.Start + shift, m.Length)).ToList());
    }

    /// <summary>How well a typed word matches one word of an entry, and the part of that word it covers.</summary>
    private readonly record struct WordMatch(float Score, Highlight Mark);

    /// <summary>The best match of a typed word among an entry's words, or null when none matches.</summary>
    private static WordMatch? Best(string typed, List<(string Word, int Start)> words)
    {
        WordMatch? best = null;
        foreach (var (word, start) in words)
        {
            var m = Match(typed, word, start);
            if (m is { } found && (best == null || found.Score > best.Value.Score)) best = found;
        }
        return best;
    }

    private static WordMatch? Match(string typed, string word, int start)
    {
        if (word == typed) return new WordMatch(1f, new Highlight(start, word.Length));
        if (word.StartsWith(typed, StringComparison.Ordinal)) return new WordMatch(0.9f, new Highlight(start, typed.Length));
        if (typed.Length >= 3 && word.IndexOf(typed, StringComparison.Ordinal) is var at and >= 0)
            return new WordMatch(0.6f, new Highlight(start + at, typed.Length));
        return Typo(typed, word, start);
    }

    /// <summary>
    /// The typed word as the word, or as its start, with a typo or two: none under four letters, one up to seven,
    /// two from eight. The whole word is marked when it's the one meant, else the start of it.
    /// </summary>
    private static WordMatch? Typo(string typed, string word, int start)
    {
        var allowed = typed.Length < 4 ? 0 : typed.Length < 8 ? 1 : 2;
        if (allowed == 0) return null;
        WordMatch? best = null;
        var bestEdits = allowed + 1;
        // The whole word first, so a tie keeps it; then its starts about as long as what was typed.
        foreach (var length in new[] { word.Length, typed.Length - 1, typed.Length, typed.Length + 1 })
        {
            if (length < 3 || length > word.Length) continue;
            var edits = Distance(typed, word[..length]);
            if (edits >= bestEdits) continue;
            bestEdits = edits;
            best = new WordMatch(0.5f - 0.1f * edits, new Highlight(start, length));
        }
        return best;
    }

    /// <summary>Edits between two words: a letter added, left out, changed, or two next to each other swapped.</summary>
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        for (var j = 1; j <= b.Length; j++)
        {
            var cost = a[i - 1] == b[j - 1] ? 0 : 1;
            d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
            if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
        }
        return d[a.Length, b.Length];
    }

    private static List<Highlight> Sorted(List<Highlight> marks) => marks.OrderBy(m => m.Start).ToList();

    /// <summary>An entry's words in lower case, with where each starts.</summary>
    private static List<(string Word, int Start)> Tokens(string text)
        => Words(text).Select(w => (text.Substring(w.Start, w.Length).ToLowerInvariant(), w.Start)).ToList();

    /// <summary>The words of a text: runs of letters and digits.</summary>
    private static IEnumerable<Highlight> Words(string text)
    {
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var inWord = i < text.Length && char.IsLetterOrDigit(text[i]);
            if (inWord && start < 0) start = i;
            else if (!inWord && start >= 0)
            {
                yield return new Highlight(start, i - start);
                start = -1;
            }
        }
    }
}
