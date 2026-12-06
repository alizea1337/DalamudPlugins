using System;
using System.Collections.Generic;
using System.Text;

namespace Provenance.Core.Logic.Updates;

public enum BlockKind
{
    Heading,
    Paragraph,
    Bullet,
}

/// <summary>A run of text in one weight.</summary>
public readonly record struct Span(string Text, bool Strong);

/// <summary>A heading (with its level: 1 for "#"), a paragraph or a bullet, as runs of text.</summary>
public sealed record MarkdownBlock(BlockKind Kind, int Level, IReadOnlyList<Span> Spans);

/// <summary>
/// Just enough Markdown for the changelog: headings, paragraphs, "-" and "*" bullets (a line under a bullet continues
/// it), and bold. Italic and code are drawn strong too: the window has no italic, and both mark a name in the notes
/// (a setting, a command).
/// </summary>
public static class Markdown
{
    public static List<MarkdownBlock> Parse(string text)
    {
        var blocks = new List<MarkdownBlock>();
        var open = new StringBuilder();
        BlockKind? openKind = null;

        void Close()
        {
            if (openKind is { } kind && open.Length > 0) blocks.Add(new MarkdownBlock(kind, 0, Inline(open.ToString())));
            open.Clear();
            openKind = null;
        }

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) { Close(); continue; }
            var hashes = 0;
            while (hashes < line.Length && line[hashes] == '#') hashes++;
            if (hashes is > 0 and <= 6 && hashes < line.Length && line[hashes] == ' ')
            {
                Close();
                blocks.Add(new MarkdownBlock(BlockKind.Heading, hashes, Inline(line[(hashes + 1)..].Trim())));
                continue;
            }
            if (line.Length > 2 && (line[0] == '-' || line[0] == '*') && line[1] == ' ')
            {
                Close();
                openKind = BlockKind.Bullet;
                open.Append(line[2..].Trim());
                continue;
            }
            // A plain line goes on with the open paragraph or bullet, or starts a paragraph.
            openKind ??= BlockKind.Paragraph;
            if (open.Length > 0) open.Append(' ');
            open.Append(line);
        }
        Close();
        return blocks;
    }

    /// <summary>"**a**", "*a*" and "`a`" become strong runs; a marker without its closing partner stays as written.</summary>
    private static List<Span> Inline(string text)
    {
        var spans = new List<Span>();
        var plain = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var marker = text[i] == '`' ? "`" : text.AsSpan(i).StartsWith("**") ? "**" : text[i] == '*' ? "*" : null;
            if (marker != null)
            {
                var from = i + marker.Length;
                var to = from < text.Length && text[from] != ' ' ? text.IndexOf(marker, from, StringComparison.Ordinal) : -1;
                if (to > from)
                {
                    if (plain.Length > 0) { spans.Add(new Span(plain.ToString(), false)); plain.Clear(); }
                    spans.Add(new Span(text[from..to], true));
                    i = to + marker.Length;
                    continue;
                }
            }
            plain.Append(text[i]);
            i++;
        }
        if (plain.Length > 0) spans.Add(new Span(plain.ToString(), false));
        return spans;
    }
}
