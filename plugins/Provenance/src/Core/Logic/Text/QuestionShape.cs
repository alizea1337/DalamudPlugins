using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Provenance.Core.Logic.Text;

/// <summary>
/// A question the game asks, as its own text gives it (an Addon row, a Warp question): the fixed parts in order, with
/// the parts the game fills in (a number, an item, a place) between them. A Yes/No prompt fits when it starts with the
/// first fixed part, ends with the last, and has every other one in between in order; spaces and line breaks and the
/// case of letters don't count. A shape with too little fixed text (a missing or blank game text above all) fits
/// nothing, so a whitelist built from texts that couldn't be read refuses instead of accepting.
/// </summary>
public sealed class QuestionShape
{
    /// <summary>Fixed characters (without spaces) a shape needs to tell its question apart.</summary>
    public const int MinFixed = 6;

    private readonly string[] parts;

    private QuestionShape(string[] parts) => this.parts = parts;

    /// <summary>The fixed text, without spaces, between the filled-in parts (one more than there are of those).</summary>
    public IReadOnlyList<string> Parts => parts;

    /// <summary>A shape from the text's pieces in order: a string for fixed text, null for a part the game fills in.</summary>
    public static QuestionShape Of(params string?[]? pieces)
    {
        // Of(null) is one filled-in part and nothing else.
        pieces ??= new string?[] { null };
        var list = new List<string>();
        var current = new StringBuilder();
        foreach (var piece in pieces)
        {
            if (piece == null)
            {
                list.Add(Normal(current.ToString()));
                current.Clear();
            }
            else current.Append(piece);
        }
        list.Add(Normal(current.ToString()));
        // Fixed text that is only spaces between two filled-in parts is no part at all.
        var merged = new List<string> { list[0] };
        for (var i = 1; i < list.Count; i++)
        {
            if (list[i].Length == 0 && i < list.Count - 1) continue;
            merged.Add(list[i]);
        }
        return new QuestionShape(merged.ToArray());
    }

    public bool Fits(string? prompt)
    {
        if (parts.Sum(p => p.Length) < MinFixed) return false;
        var p = Normal(prompt ?? "");
        if (parts.Length == 1) return string.Equals(p, parts[0], StringComparison.CurrentCultureIgnoreCase);
        var first = parts[0];
        var last = parts[^1];
        if (p.Length < first.Length + last.Length
            || !p.StartsWith(first, StringComparison.CurrentCultureIgnoreCase)
            || !p.EndsWith(last, StringComparison.CurrentCultureIgnoreCase))
            return false;
        var at = first.Length;
        var end = p.Length - last.Length;
        for (var i = 1; i < parts.Length - 1; i++)
        {
            var found = p.IndexOf(parts[i], at, end - at, StringComparison.CurrentCultureIgnoreCase);
            if (found < 0) return false;
            at = found + parts[i].Length;
        }
        return true;
    }

    /// <summary>Whether the prompt fits any of the shapes (none: never).</summary>
    public static bool AnyFits(string? prompt, IEnumerable<QuestionShape> shapes) => shapes.Any(s => s.Fits(prompt));

    /// <summary>Without spaces, line breaks and soft hyphens.</summary>
    private static string Normal(string text)
        => new(text.Where(c => !char.IsWhiteSpace(c) && c != '­').ToArray());
}
