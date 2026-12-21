using System.Globalization;
using System.Text;

namespace TableUI.Logic;

/// <summary>The report as it is written: plain lines under "## " headings.</summary>
internal sealed class ReportText
{
    private readonly StringBuilder text = new();

    public void Line(string line = "") => text.Append(line).Append('\n');

    /// <summary>A heading, with an empty line before it.</summary>
    public void Section(string title)
    {
        Line();
        Line("## " + title);
    }

    /// <summary>
    /// Each part is written on its own: one that fails says so, and the rest still comes. Only the exception's type:
    /// a message could carry text read from the game.
    /// </summary>
    public void Part(string what, Action body)
    {
        try { body(); }
        catch (Exception e) { Line($"({what} couldn't be written: {e.GetType().Name})"); }
    }

    public override string ToString() => text.ToString();
}

/// <summary>Everything the report says besides the table: gathered on the framework thread, written here.</summary>
/// <param name="Logs">Debug log files by name, oldest first, each its text (or its tail).</param>
internal sealed record ReportFacts(string Plugin, string Version, string Language, DateTimeOffset Made, float UiScale,
    string SettingsJson, IReadOnlyList<string> Plugins, IReadOnlyList<(string Name, string Text)> Logs);

internal static class BugReportText
{
    /// <param name="table">Writes the table's state and reading (the plugin's own part), under "## Table".</param>
    public static string Build(ReportFacts facts, Action<ReportText> table)
    {
        var report = new ReportText();
        report.Line($"{facts.Plugin} bug report");
        report.Line(string.Create(CultureInfo.InvariantCulture,
            $"Version {facts.Version}, game language {facts.Language}, made {facts.Made.DateTime:yyyy-MM-dd HH:mm:ss} local ({facts.Made.UtcDateTime:HH:mm:ss} UTC), interface scale {facts.UiScale:0.00}"));
        report.Line("No character, world, retainer or opponent names are in this report.");
        report.Section("Table");
        report.Part("The table's state", () => table(report));
        report.Section("Settings");
        report.Line(facts.SettingsJson);
        report.Section("Plugins loaded");
        report.Line(string.Join(", ", facts.Plugins));
        foreach (var (name, text) in facts.Logs)
        {
            report.Section("Debug log: " + name);
            report.Line(text.TrimEnd('\n'));
        }
        return report.ToString();
    }
}

internal static class LogText
{
    /// <summary>A debug log line: "21:05:09.120 [table] text", with "[!]" before a problem.</summary>
    public static string Line(DateTime at, string area, bool problem, string text) =>
        $"{at.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} [{area}] {(problem ? "[!] " : "")}{text}";

    /// <summary>
    /// A log template as Dalamud's log takes it ("input {Code} {Argument}") with its values in order. "{Name:0.0}"
    /// formats, "{@Name}" is the plain value, "{{" and "}}" are braces; a hole without a value stays as written.
    /// </summary>
    public static string Render(string template, object?[] args)
    {
        var text = new StringBuilder(template.Length + 32);
        int next = 0;
        for (int i = 0; i < template.Length; i++)
        {
            char c = template[i];
            if (c is '{' or '}' && i + 1 < template.Length && template[i + 1] == c) { text.Append(c); i++; continue; }
            int end = c == '{' ? template.IndexOf('}', i + 1) : -1;
            if (end < 0) { text.Append(c); continue; }
            var hole = template.AsSpan(i + 1, end - i - 1);
            if (next >= args.Length) text.Append(template, i, end - i + 1);
            else
            {
                int colon = hole.IndexOf(':');
                string? format = colon >= 0 ? hole[(colon + 1)..].ToString() : null;
                text.Append(args[next++] switch
                {
                    null => "null",
                    IFormattable f => f.ToString(format, CultureInfo.InvariantCulture),
                    var v => v.ToString(),
                });
            }
            i = end;
        }
        return text.ToString();
    }

    /// <summary>
    /// The end of a log file as text. Unless the bytes are the whole file, they start somewhere in a line: that part
    /// line is left out.
    /// </summary>
    public static string Tail(ReadOnlySpan<byte> bytes, bool wholeFile)
    {
        if (!wholeFile)
        {
            int newline = bytes.IndexOf((byte)'\n');
            bytes = newline < 0 ? [] : bytes[(newline + 1)..];
        }
        return Encoding.UTF8.GetString(bytes);
    }
}
