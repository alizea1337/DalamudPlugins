using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Text;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>The menu that asks for a fortune's price ("Pay 1,000 … for a cosmic fortune?", with Yes and No as its entries).</summary>
public static class DrawMenu
{
    /// <summary>The entry that pays, or -1 when this isn't the price question: the menu is left alone.</summary>
    /// <param name="yesText">The game's own text of that entry.</param>
    /// <param name="atOrbitingway">The conversation is with Orbitingway: enough when the question itself can't be read or isn't known.</param>
    public static int YesEntry(string? prompt, IReadOnlyList<string> entries, IReadOnlyList<QuestionShape> priceShapes, string yesText, bool atOrbitingway)
    {
        var yes = Bare(yesText);
        if (yes.Length == 0 || !atOrbitingway && !QuestionShape.AnyFits(prompt, priceShapes)) return -1;
        for (var i = 0; i < entries.Count; i++)
            if (Bare(entries[i]).Equals(yes, StringComparison.CurrentCultureIgnoreCase)) return i;
        return -1;
    }

    /// <summary>What to look for in the menu for an entry's sheet text: up to the price in brackets, which the sheet has empty (full-width ones in Japanese).</summary>
    public static string Label(string text)
    {
        var cut = text.IndexOfAny(['(', '（']);
        return Bare(cut > 0 ? text[..cut] : text);
    }

    private static string Bare(string entry) => entry.Trim().TrimEnd('.');
}
