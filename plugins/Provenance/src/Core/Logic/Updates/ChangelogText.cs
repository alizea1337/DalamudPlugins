using System.Collections.Generic;

namespace Provenance.Core.Logic.Updates;

/// <summary>Reads one version's entry out of CHANGELOG.md, where each entry starts with a "## 0.35.0" heading.</summary>
public static class ChangelogText
{
    /// <summary>The entry's text without its heading, or null when the changelog has no heading for that version.</summary>
    public static string? Entry(string markdown, string version)
    {
        if (!Releases.TryParse(version, out var wanted)) return null;
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var body = new List<string>();
        var inside = false;
        foreach (var line in lines)
        {
            if (line.StartsWith("## "))
            {
                if (inside) break;
                // Only a heading that is a version and that version: "## 0.3" is not 0.35.0.
                inside = Releases.TryParse(line[3..], out var v) && v == wanted;
                continue;
            }
            if (inside) body.Add(line);
        }
        return inside ? string.Join("\n", body).Trim() : null;
    }
}
