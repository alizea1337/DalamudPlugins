using System.Text;
using TableUI.Logic;
using Xunit;

public class ReportTextTests
{
    private static ReportFacts Facts(params (string, string)[] logs) => new(
        Plugin: "Tenpai", Version: "0.1.0.0", Language: "German",
        Made: new DateTimeOffset(2026, 12, 20, 21, 5, 9, TimeSpan.FromHours(1)), UiScale: 1.5f,
        SettingsJson: "{\"Autoplay\":false}", Plugins: ["Provenance 0.55.0", "Tenpai 0.1.0.0"], Logs: logs);

    [Fact]
    public void TheHeaderSaysVersionLanguageBothTimesAndScale()
    {
        var lines = BugReportText.Build(Facts(), _ => { }).Split('\n');
        Assert.Equal("Tenpai bug report", lines[0]);
        Assert.Equal("Version 0.1.0.0, game language German, made 2026-12-20 21:05:09 local (20:05:09 UTC), interface scale 1.50", lines[1].TrimEnd('\r'));
        Assert.Contains(lines, l => l.StartsWith("No character, world, retainer or opponent names", StringComparison.Ordinal));
    }

    [Fact]
    public void SectionsComeInOrderWithTheLogLast()
    {
        var text = BugReportText.Build(Facts(("session-2026-12-20_21-00-00", "21:00:00.000 [plugin] started\n")),
            r => r.Line("state 6, 14 hand slots"));
        int table = text.IndexOf("## Table", StringComparison.Ordinal);
        int settings = text.IndexOf("## Settings", StringComparison.Ordinal);
        int plugins = text.IndexOf("## Plugins loaded", StringComparison.Ordinal);
        int log = text.IndexOf("## Debug log: session-2026-12-20_21-00-00", StringComparison.Ordinal);
        Assert.True(table > 0 && table < settings && settings < plugins && plugins < log);
        Assert.Contains("state 6, 14 hand slots", text);
        Assert.Contains("{\"Autoplay\":false}", text);
        Assert.Contains("Provenance 0.55.0, Tenpai 0.1.0.0", text);
        Assert.Contains("21:00:00.000 [plugin] started", text);
    }

    [Fact]
    public void APartThatFailsSaysSoWithoutItsMessageAndTheRestFollows()
    {
        var text = BugReportText.Build(Facts(), _ => throw new InvalidOperationException("Opponent Name"));
        Assert.Contains("(The table's state couldn't be written: InvalidOperationException)", text);
        Assert.DoesNotContain("Opponent Name", text);
        Assert.Contains("## Settings", text);
    }

    [Fact]
    public void ALogLineHasTimeAreaAndAMarkForAProblem()
    {
        var at = new DateTime(2026, 12, 20, 9, 3, 4, 56);
        Assert.Equal("09:03:04.056 [table] input 7 3", LogText.Line(at, "table", false, "input 7 3"));
        Assert.Equal("09:03:04.056 [saucer] [!] queue stopped", LogText.Line(at, "saucer", true, "queue stopped"));
    }

    [Fact]
    public void ATemplateIsFilledInOrderWithFormatsAndEscapes()
    {
        Assert.Equal("Tenpai input 7 3 (autoplay True)",
            LogText.Render("Tenpai input {Code} {Argument} (autoplay {Autoplay})", [7, 3, true]));
        Assert.Equal("budget 1.5 s, {literal}, rows 1,2", LogText.Render("budget {Seconds:0.0} s, {{literal}}, rows {@Rows}", [1.5, "1,2"]));
        Assert.Equal("missing {Value}", LogText.Render("missing {Value}", []));
    }

    [Fact]
    public void TheTailOfALogStartsOnAWholeLine()
    {
        var bytes = Encoding.UTF8.GetBytes("rt of a line\n10:00:00.000 [table] one\n10:00:01.000 [table] two\n");
        Assert.Equal("10:00:00.000 [table] one\n10:00:01.000 [table] two\n", LogText.Tail(bytes, wholeFile: false));
        Assert.Equal("rt of a line\n10:00:00.000 [table] one\n10:00:01.000 [table] two\n", LogText.Tail(bytes, wholeFile: true));
    }
}
