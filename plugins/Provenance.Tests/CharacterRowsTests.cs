using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// <c>Configuration.CharacterRows</c> ties each live setting to the property it is kept under per character. Configuration.cs
/// needs Dalamud, so the tests can't run its rows: this reads them from the source instead (as ArchitectureTests does) and
/// checks that each row's getter and setter name the same live setting and the same kept property, so a row that reads one
/// setting and writes another fails here instead of mixing two characters' settings.
/// </summary>
public sealed class CharacterRowsTests
{
    private sealed record Row(string Kind, string LiveGet, string LiveSet, string KeptGet, string KeptSet);

    [Fact]
    public void Every_row_reads_and_writes_the_same_live_setting_and_the_same_kept_property()
    {
        var (rows, _) = Read();
        Assert.NotEmpty(rows);
        foreach (var row in rows)
        {
            Assert.Equal(LiveTarget(row.LiveGet), SetTarget(row.LiveSet));
            var kept = Regex.Match(row.KeptGet, @"^k => k\.(\w+)$");
            Assert.True(kept.Success, $"kept getter \"{row.KeptGet}\" isn't k => k.Property");
            Assert.Equal($"(k, v) => k.{kept.Groups[1].Value} = v", row.KeptSet);
        }
    }

    [Fact]
    public void Every_kept_property_has_one_row_of_its_kind_and_no_live_setting_has_two()
    {
        var (rows, properties) = Read();
        var kept = rows.Select(r => Regex.Match(r.KeptGet, @"^k => k\.(\w+)$").Groups[1].Value).ToList();
        Assert.Equal(properties.Keys.OrderBy(p => p), kept.OrderBy(p => p));
        Assert.Equal(rows.Count, rows.Select(r => LiveTarget(r.LiveGet)).Distinct().Count());
        foreach (var (row, property) in rows.Zip(kept))
            Assert.True(row.Kind == "Set" == properties[property].StartsWith("HashSet<"), $"{property} ({properties[property]}) is in a .{row.Kind} row");
    }

    /// <summary>What a live getter reads: <c>c => c.A.B</c>, or a place tick <c>PlaceList.Ticked(c.Places.List, p => p.F)</c>.</summary>
    private static string LiveTarget(string get)
    {
        if (Regex.Match(get, @"^c => PlaceList\.Ticked\((.+), p => p\.(\w+)\)$") is { Success: true } ticked)
            return $"{ticked.Groups[1].Value} tick {ticked.Groups[2].Value}";
        var plain = Regex.Match(get, @"^c => (c(?:\.\w+)+)$");
        Assert.True(plain.Success, $"live getter \"{get}\" isn't c => c.Path or a place tick");
        return plain.Groups[1].Value;
    }

    /// <summary>What a live setter writes: <c>(c, v) => c.A.B = v</c>, or <c>PlaceList.Tick(c.Places.List, v, (p, on) => p.F = on)</c>.</summary>
    private static string SetTarget(string set)
    {
        if (Regex.Match(set, @"^\(c, v\) => PlaceList\.Tick\((.+), v, \(p, on\) => p\.(\w+) = on\)$") is { Success: true } tick)
            return $"{tick.Groups[1].Value} tick {tick.Groups[2].Value}";
        var plain = Regex.Match(set, @"^\(c, v\) => (c(?:\.\w+)+) = v$");
        Assert.True(plain.Success, $"live setter \"{set}\" isn't (c, v) => c.Path = v or a place tick");
        return plain.Groups[1].Value;
    }

    /// <summary>The rows as written in Configuration.cs, and the <c>CharacterSettings</c> properties with their types.</summary>
    private static (List<Row> Rows, Dictionary<string, string> Properties) Read([CallerFilePath] string here = "")
    {
        var text = File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "Provenance", "src", "Configuration.cs"));
        const string start = "CharacterRows = new CharacterValues<Configuration, CharacterSettings>()";
        var at = text.IndexOf(start, System.StringComparison.Ordinal);
        Assert.True(at >= 0, "CharacterRows not found in Configuration.cs");
        at += start.Length;
        var rows = new List<Row>();
        while (Regex.Match(text[at..], @"^\s*\.(Value|Optional|Set)\(") is { Success: true } call)
        {
            at += call.Length;
            var args = new List<string>();
            var depth = 0;
            var from = at;
            for (; depth >= 0; at++)
            {
                var ch = text[at];
                if (ch is '(' or '<' && !(ch == '<' && text[at - 1] == ' ')) depth++;
                else if (ch is ')' or '>' && !(ch == '>' && text[at - 1] == '=')) depth--;
                if (depth == 0 && ch == ',' || depth < 0) { args.Add(Regex.Replace(text[from..at], @"\s+", " ").Trim()); from = at + 1; }
            }
            Assert.True(args.Count == 4, $"a .{call.Groups[1].Value} row with {args.Count} parts: {string.Join(" | ", args)}");
            rows.Add(new Row(call.Groups[1].Value, args[0], args[1], args[2], args[3]));
        }
        var body = Regex.Match(text, @"public sealed class CharacterSettings\s*\{(.*?)\n\}", RegexOptions.Singleline).Groups[1].Value;
        var properties = Regex.Matches(body, @"public ([\w.<>]+)\? (\w+) \{ get; set; \}")
            .ToDictionary(m => m.Groups[2].Value, m => m.Groups[1].Value);
        Assert.NotEmpty(properties);
        return (rows, properties);
    }
}
