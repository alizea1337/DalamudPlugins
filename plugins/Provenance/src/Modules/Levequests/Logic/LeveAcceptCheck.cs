using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>Why an acceptance is refused right before its press or its confirmation.</summary>
internal enum AcceptRefusal { None, Unreadable, NotOffered, Ambiguous, LargeScaleOff, OverBudget, NotOurs, OtherLeve, CostChanged }

/// <summary>
/// Binds an acceptance to the leve the run expects, because the game's own question shape ignores names and numbers and
/// would fit a prompt for another leve. Before the press: the counter window lists the expected leve by its name exactly
/// once, the name belongs to that leve only, and its cost (from the sheet) fits the budget and the large-scale setting.
/// At the confirmation: the prompt fits the game's acceptance text, the longest leve name it holds is the expected one
/// (so "… (L)" never passes for the ordinary leve), and the one number in it is the expected cost. Anything unreadable
/// refuses.
/// </summary>
internal static class LeveAcceptCheck
{
    /// <param name="offered">The leve names the counter window lists now; null when it can't be read.</param>
    /// <param name="levesNamed">The delivery leves with this name (any class).</param>
    public static AcceptRefusal Window(LeveInfo expected, string name, IReadOnlyList<string>? offered, Func<string, IReadOnlyList<uint>> levesNamed,
        int spendable, bool largeScale)
    {
        if (offered == null || Plain(name).Length == 0) return AcceptRefusal.Unreadable;
        var want = Plain(name);
        if (offered.Count(o => Plain(o) == want) != 1) return AcceptRefusal.NotOffered;
        var named = levesNamed(name);
        if (named.Count != 1 || named[0] != expected.Id) return AcceptRefusal.Ambiguous;
        return LeveBudget.Refusal(expected, spendable, largeScale) switch
        {
            LeveRefusal.LargeScaleOff => AcceptRefusal.LargeScaleOff,
            LeveRefusal.Budget => AcceptRefusal.OverBudget,
            _ => AcceptRefusal.None,
        };
    }

    /// <param name="fitsShape">The prompt fits the game's acceptance question (Addon 1092).</param>
    /// <param name="allNames">Every delivery leve's name, to find the one the prompt holds.</param>
    public static AcceptRefusal Prompt(LeveInfo expected, string name, string? prompt, bool fitsShape, IEnumerable<string> allNames)
    {
        if (prompt == null) return AcceptRefusal.Unreadable;
        if (!fitsShape) return AcceptRefusal.NotOurs;
        var text = Squeezed(prompt);
        var want = Squeezed(name);
        var held = allNames.Select(Squeezed).Where(n => n.Length > 0 && text.Contains(n, StringComparison.Ordinal)).OrderByDescending(n => n.Length).FirstOrDefault();
        if (want.Length == 0 || held != want) return AcceptRefusal.OtherLeve;
        var numbers = Numbers(text.Replace(want, " ", StringComparison.Ordinal));
        if (numbers.Count != 1) return AcceptRefusal.Unreadable;
        return numbers[0] == expected.AllowanceCost ? AcceptRefusal.None : AcceptRefusal.CostChanged;
    }

    /// <summary>A text without the game's private-use glyphs and soft hyphens, trimmed.</summary>
    public static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var c in text)
            if (c != '­' && c is not (>= '' and <= '')) plain.Append(c);
        return plain.ToString().Trim();
    }

    /// <summary>Plain, and without any white space (a prompt can wrap inside a name).</summary>
    private static string Squeezed(string text) => new(Plain(text).Where(c => !char.IsWhiteSpace(c)).ToArray());

    private static List<int> Numbers(string text)
    {
        var numbers = new List<int>();
        var run = 0;
        var inRun = false;
        foreach (var c in text + " ")
        {
            if (c is >= '0' and <= '9') { run = Math.Min(run * 10 + (c - '0'), 100000); inRun = true; }
            else if (inRun) { numbers.Add(run); run = 0; inRun = false; }
        }
        return numbers;
    }
}
