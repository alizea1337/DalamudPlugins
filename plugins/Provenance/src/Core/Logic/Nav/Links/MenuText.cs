using System;
using System.Collections.Generic;
using System.Text;

namespace Provenance.Core.Logic.Nav.Links;

/// <summary>
/// A menu entry against the game's own text for it (a <c>Warp</c>'s name, a stop's place name), as the window shows it
/// and as the sheet has it: soft hyphens and zero-width breaks dropped, any run of spaces, non-breaking spaces and line
/// breaks one space, the ends trimmed, case ignored. Accents and real hyphens count.
/// </summary>
public static class MenuText
{
    /// <summary>The text as it is compared.</summary>
    public static string Plain(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var b = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (c is '­' or '​' or '‌' or '‍' or '﻿') continue;
            if (char.IsWhiteSpace(c) || c == ' ' || c == ' ')
            {
                space = b.Length > 0;
                continue;
            }
            if (space) b.Append(' ');
            space = false;
            b.Append(char.ToLowerInvariant(c));
        }
        return b.ToString();
    }

    /// <summary>Whether a menu entry reads as one of the wanted texts.</summary>
    public static bool Same(string? entry, string? wanted) => Plain(wanted) is { Length: > 0 } w && Plain(entry) == w;

    /// <summary>The first entry that reads as one of the wanted texts, or -1.</summary>
    public static int Find(IReadOnlyList<string> entries, IReadOnlyList<string> wanted)
    {
        for (var i = 0; i < entries.Count; i++)
            foreach (var w in wanted)
                if (Same(entries[i], w)) return i;
        return -1;
    }
}
