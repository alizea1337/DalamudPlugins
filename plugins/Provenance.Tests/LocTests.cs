using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Text;
using static Provenance.Core.Logic.Text.Loc;
using Xunit;

namespace Provenance.Tests;

/// <summary>Loc and the German table use process-wide state: these tests don't run beside each other.</summary>
[CollectionDefinition("Loc", DisableParallelization = true)]
public class LocCollection;

[Collection("Loc")]
public class LocTests : IDisposable
{
    public void Dispose() => Loc.Use(UiLanguage.English, null);

    [Fact]
    public void English_text_comes_back_as_written()
    {
        Loc.Use(UiLanguage.English, null);
        var n = 3;
        Assert.Equal("Start", L("Start"));
        Assert.Equal("Craft 3 of 1,200", L($"Craft {n} of {1200:N0}"));
    }

    [Fact]
    public void German_text_puts_values_where_the_table_says()
    {
        Loc.Use(UiLanguage.German, new Dictionary<string, string>
        {
            ["Start"] = "Starten",
            ["Craft {0} of {1:N0}"] = "Herstellung {0} von {1:N0}",
            ["{0} left for {1}"] = "Für {1} bleiben {0}",
        });
        int n = 3, total = 1200;
        Assert.Equal("Starten", L("Start"));
        Assert.Equal("Herstellung 3 von 1.200", L($"Craft {n} of {total:N0}"));
        Assert.Equal("Für Potkin bleiben 5", L($"{5} left for {"Potkin"}"));
    }

    [Fact]
    public void A_text_the_table_lacks_shows_in_English_with_German_numbers()
    {
        Loc.Use(UiLanguage.German, new Dictionary<string, string>());
        Assert.Equal("Untranslated", L("Untranslated"));
        Assert.Equal("1.234 scrips", L($"{1234:N0} scrips"));
    }

    [Fact]
    public void A_broken_translation_falls_back_to_the_English_text()
    {
        Loc.Use(UiLanguage.German, new Dictionary<string, string> { ["{0} items"] = "{1} Gegenstände" });
        Assert.Equal("4 items", L($"{4} items"));
    }

    [Fact]
    public void The_German_countdown_ends_in_one_full_stop_before_the_next_sentence()
    {
        Loc.Use(UiLanguage.German, new Dictionary<string, string>
        {
            ["{0} min"] = "{0} Min.",
            ["Waiting for {0}: its node opens in {1}"] = "Warte auf {0}: Der Sammelpunkt öffnet in {1}",
            ["Gave up on a node for a while; trying it again soon"] = "Einen Sammelplatz aufgegeben",
        });
        Assert.Equal("Warte auf Birkenholz: Der Sammelpunkt öffnet in 7 Min. Einen Sammelplatz aufgegeben",
            TimedNodeWindows.WaitingText([(2, TimeSpan.FromMinutes(7))], _ => "Birkenholz", gaveUp: true));
    }

    [Fact]
    public void Braces_in_the_text_survive()
    {
        Loc.Use(UiLanguage.English, null);
        Assert.Equal("Use {curly} 2", L($"Use {{curly}} {2}"));
    }

    [Theory]
    [InlineData(UiLanguage.Automatic, true, UiLanguage.German)]
    [InlineData(UiLanguage.Automatic, false, UiLanguage.English)]
    [InlineData(UiLanguage.English, true, UiLanguage.English)]
    [InlineData(UiLanguage.German, false, UiLanguage.German)]
    public void Automatic_follows_the_game(UiLanguage setting, bool gameIsGerman, UiLanguage expected)
        => Assert.Equal(expected, Loc.Resolve(setting, gameIsGerman));
}

/// <summary>Every text the code wraps in L(...) has a German version, and the German table holds nothing the code no longer says.</summary>
public class TranslationCoverageTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "plugins", "Provenance", "src"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("The repository root wasn't found above the test assembly.");
    }

    private static Dictionary<string, string> German()
        => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Root(), "plugins", "Provenance", "Resources", "Lang", "de.json")))!;

    /// <summary>Every key the code uses, with where it is (file:line), and calls the scanner can't read.</summary>
    private static (Dictionary<string, string> Keys, List<string> Unreadable) Keys()
    {
        var keys = new Dictionary<string, string>();
        var bad = new List<string>();
        var src = Path.Combine(Root(), "plugins", "Provenance", "src");
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"(?<![\w.])L\(\s*(?<dollar>\$?)"""))
            {
                // Examples in comments aren't texts the code shows.
                var lineStart = text.LastIndexOf('\n', Math.Max(0, m.Index - 1)) + 1;
                if (text[lineStart..m.Index].Contains("//")) continue;
                var line = text[..m.Index].Count(c => c == '\n') + 1;
                var where = $"{Path.GetRelativePath(src, file)}:{line}";
                var start = m.Index + m.Length;
                if (TemplateAt(text, start, m.Groups["dollar"].Length > 0, out var key, out var end) &&
                    Regex.IsMatch(text[end..Math.Min(text.Length, end + 40)], @"^\s*\)"))
                    keys.TryAdd(key, where);
                else bad.Add(where);
            }
        }
        return (keys, bad);
    }

    /// <summary>Reads a C# string literal (plain or interpolated) from just after its opening quote into the key Loc files it under.</summary>
    private static bool TemplateAt(string s, int i, bool interpolated, out string key, out int end)
    {
        var sb = new StringBuilder();
        var index = 0;
        key = "";
        end = i;
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '"') { key = sb.ToString(); end = i + 1; return true; }
            if (c == '\\')
            {
                var n = s[i + 1];
                switch (n)
                {
                    case 'n': sb.Append('\n'); i += 2; continue;
                    case 't': sb.Append('\t'); i += 2; continue;
                    case 'u': sb.Append((char)Convert.ToInt32(s.Substring(i + 2, 4), 16)); i += 6; continue;
                    default: sb.Append(n); i += 2; continue;
                }
            }
            if (interpolated && c == '{')
            {
                if (s[i + 1] == '{') { sb.Append("{{"); i += 2; continue; }
                // A value: up to its closing brace, with an alignment (",n") or a format (":fmt") at the top level.
                var depth = 0;
                var j = i + 1;
                int? comma = null, colon = null;
                for (; j < s.Length; j++)
                {
                    var d = s[j];
                    if (d == '"') { j = SkipString(s, j); continue; }
                    if (d is '(' or '[' or '{') depth++;
                    else if (d is ')' or ']') depth--;
                    else if (d == '}') { if (depth == 0) break; depth--; }
                    else if (depth == 0 && d == ',' && colon == null) comma ??= j;
                    else if (depth == 0 && d == ':' && colon == null) colon = j;
                }
                sb.Append('{').Append(index++);
                if (comma is { } k) sb.Append(',').Append(s[(k + 1)..(colon ?? j)].Trim());
                if (colon is { } f) sb.Append(':').Append(s[(f + 1)..j]);
                sb.Append('}');
                i = j + 1;
                continue;
            }
            if (interpolated && c == '}' && s[i + 1] == '}') { sb.Append("}}"); i += 2; continue; }
            if (!interpolated && c is '{' or '}') { sb.Append(c); i++; continue; }
            sb.Append(c);
            i++;
        }
        return false;
    }

    private static int SkipString(string s, int j)
    {
        for (var k = j + 1; k < s.Length; k++)
        {
            if (s[k] == '\\') { k++; continue; }
            if (s[k] == '"') return k;
        }
        return s.Length;
    }

    private static IEnumerable<string> Places(string text)
        => Regex.Matches(text.Replace("{{", "").Replace("}}", ""), @"\{(\d+)").Select(m => m.Groups[1].Value).Distinct().Order();

    [Fact]
    public void Every_text_in_L_is_read_as_one_literal()
    {
        var (_, bad) = Keys();
        Assert.True(bad.Count == 0, "L(...) must take one string literal (no concatenation or variables):\n" + string.Join("\n", bad));
    }

    [Fact]
    public void Every_text_in_L_has_a_German_version()
    {
        var (keys, _) = Keys();
        var german = German();
        var missing = keys.Where(k => !german.ContainsKey(k.Key)).Select(k => $"{k.Value}: {k.Key}").ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} texts have no German version in Resources/Lang/de.json:\n" + string.Join("\n", missing.Take(80)));
    }

    [Fact]
    public void The_German_table_holds_only_texts_the_code_uses()
    {
        var (keys, _) = Keys();
        var stale = German().Keys.Where(k => !keys.ContainsKey(k)).ToList();
        Assert.True(stale.Count == 0, "Resources/Lang/de.json has texts the code no longer uses:\n" + string.Join("\n", stale.Take(80)));
    }

    [Fact]
    public void Each_German_text_keeps_the_values_of_its_English_text()
    {
        var wrong = German().Where(p => !Places(p.Key).SequenceEqual(Places(p.Value))).Select(p => $"{p.Key} -> {p.Value}").ToList();
        Assert.True(wrong.Count == 0, "These German texts drop or add a value place:\n" + string.Join("\n", wrong));
    }

    [Fact]
    public void Each_German_text_breaks_lines_where_its_English_text_does()
    {
        // A "\\n" in the JSON reaches the screen as the two characters \n instead of a line break.
        var wrong = German().Where(p => p.Key.Count(c => c == '\n') != p.Value.Count(c => c == '\n') || p.Value.Contains("\\n"))
            .Select(p => p.Key).ToList();
        Assert.True(wrong.Count == 0, "These German texts break lines differently from the English:\n" + string.Join("\n", wrong));
    }
}
