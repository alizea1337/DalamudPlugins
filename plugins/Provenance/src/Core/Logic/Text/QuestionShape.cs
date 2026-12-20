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

    /// <summary>Fixed characters a shape needs when it opens or ends with a gap (a name first, a list last): more, since anything may stand there.</summary>
    public const int MinFixedWithOpenEnd = 10;

    /// <summary>Macros that only format the text (colours, bold, edges): they show nothing, so they are no gap.</summary>
    private static readonly HashSet<string> Formatting = new(StringComparer.OrdinalIgnoreCase)
    {
        "color", "edgecolor", "shadowcolor", "colortype", "edgecolortype", "bold", "italic", "edge", "shadow", "scale", "wait",
    };

    private readonly string[] parts;
    private readonly string? exact;

    private QuestionShape(string[] parts) => this.parts = parts;

    private QuestionShape(string text) : this([Normal(text)]) => exact = text;

    /// <summary>A fully rendered prompt. Even case and whitespace must agree on every read.</summary>
    public static QuestionShape Exact(string text) => new(text);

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

    /// <summary>
    /// A shape from a game text as Lumina writes it out as a macro string: line breaks (<c>&lt;br&gt;</c>), non-breaking
    /// spaces and hyphens are text, soft hyphens and formatting macros are nothing, any other macro (a number, a name, a
    /// condition) is a gap; <c>\</c> escapes the next character.
    /// </summary>
    public static QuestionShape FromMacro(string macro) => Of(Pieces(macro).ToArray());

    /// <summary>The pieces of a macro string: text, or null for a gap (see <see cref="FromMacro"/>).</summary>
    public static List<string?> Pieces(string macro)
    {
        var pieces = new List<string?>();
        var text = new StringBuilder();
        var i = 0;
        while (i < macro.Length)
        {
            var c = macro[i];
            if (c == '\\' && i + 1 < macro.Length)
            {
                text.Append(macro[i + 1]);
                i += 2;
                continue;
            }
            if (c != '<')
            {
                text.Append(c);
                i++;
                continue;
            }
            // The macro, to its closing bracket: macros nest, escaped brackets don't count, and neither does a comparison
            // inside square brackets ("<if([lnum1>0],…)>").
            var depth = 0;
            var square = 0;
            var end = i;
            for (; end < macro.Length; end++)
            {
                var m = macro[end];
                if (m == '\\') { end++; continue; }
                if (m == '[') square++;
                else if (m == ']') square = Math.Max(0, square - 1);
                else if (square > 0) continue;
                else if (m == '<') depth++;
                else if (m == '>' && --depth == 0) break;
            }
            var body = macro[(i + 1)..Math.Min(end, macro.Length)];
            var name = body.Split('(')[0].Trim();
            switch (name.ToLowerInvariant())
            {
                case "br": text.Append('\n'); break;
                case "nbsp": text.Append(' '); break;
                case "hyphen": case "\u2013": text.Append('-'); break;
                case "-": case "softhyphen": break;
                default:
                    if (Formatting.Contains(name)) break;
                    pieces.Add(text.ToString());
                    text.Clear();
                    pieces.Add(null);
                    break;
            }
            i = end + 1;
        }
        pieces.Add(text.ToString());
        return pieces;
    }

    public bool Fits(string? prompt)
    {
        var fixedLength = parts.Sum(p => p.Length);
        if (fixedLength < MinFixed) return false;
        if (exact != null) return prompt == exact;
        if (parts.Length > 1 && (parts[0].Length == 0 || parts[^1].Length == 0) && fixedLength < MinFixedWithOpenEnd) return false;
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
    internal static string Normal(string text)
        => new(text.Where(c => !char.IsWhiteSpace(c) && c != '­').ToArray());
}
