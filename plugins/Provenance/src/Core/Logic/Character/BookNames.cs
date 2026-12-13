using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Character;

/// <summary>
/// A job's master books or folklore tomes all start with the same words ("Master Blacksmith I",
/// "Master Blacksmith: Glamours"). The Character page shows those words once and each book by what's left
/// ("I", "Glamours"). Works on whole words, so it holds for any game language that puts spaces between them.
/// </summary>
public static class BookNames
{
    private static readonly char[] Separators = { ':', '-', '–', '—', ',' };

    /// <summary>The words every name starts with, and each name without them (in the same order).
    /// When no name would be left with a part of its own, the prefix is empty and the names stay whole.</summary>
    public static (string Prefix, IReadOnlyList<string> Short) Split(IReadOnlyList<string> names)
    {
        if (names.Count < 2) return ("", names.ToList());
        var words = names.Select(Words).ToList();
        var common = 0;
        while (words.All(w => w.Length > common) && words.All(w => Same(w[common], words[0][common]))) common++;
        if (common == 0) return ("", names.ToList());
        var prefix = string.Join(' ', words[0].Take(common)).TrimEnd(Separators).TrimEnd();
        var rest = names.Select(n => Shorten(n, prefix)).ToList();
        // Shorten keeps a name whole when nothing of its own is left ("Master Weaver" beside "Master Weaver II").
        return rest.Where((r, i) => r == names[i]).Any() ? ("", names.ToList()) : (prefix, rest);
    }

    /// <summary>The name without the prefix's words and the separator after them, or the whole name when it
    /// doesn't start with them (or nothing would be left).</summary>
    public static string Shorten(string name, string prefix)
    {
        if (prefix.Length == 0) return name;
        var p = Words(prefix);
        var w = Words(name);
        if (w.Length <= p.Length) return name;
        for (var i = 0; i < p.Length; i++)
            if (!Same(w[i], p[i])) return name;
        var rest = string.Join(' ', w.Skip(p.Length)).TrimStart(Separators).Trim();
        return rest.Length == 0 ? name : rest;
    }

    private static string[] Words(string name) => name.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Two words match when they differ only by a separator stuck to their end ("Blacksmith:").</summary>
    private static bool Same(string a, string b) =>
        string.Equals(a.TrimEnd(Separators), b.TrimEnd(Separators), StringComparison.Ordinal) && a.TrimEnd(Separators).Length > 0;
}
