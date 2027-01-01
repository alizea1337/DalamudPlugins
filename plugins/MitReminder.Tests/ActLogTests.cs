using System.Text;
using System.Text.Json;

namespace MitReminder.Tests;

public sealed class ActLogTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("MitReminder-ACT-").FullName;
    private static readonly EncounterData Fight = EncounterData.For("M9S");
    private static readonly DateTimeOffset Stamp = new(2026, 2, 20, 12, 14, 17, TimeSpan.FromHours(1));
    private static readonly long Zero = Stamp.ToUnixTimeMilliseconds();

    private string PathOne => Path.Combine(folder, "Network_12345_20260220.log");
    private static string Line(string type = "20", string skill = "B384", string source = "40001234",
        string duration = "4.700", DateTimeOffset? at = null) =>
        $"{type}|{at ?? Stamp:O}|{source}|Example NPC|{skill}|Action|E0000000||{duration}|" +
        (type == "20" ? "0|0|0|0|" : new string('|', 45)) + "end\r\n";

    [Theory]
    [InlineData("20", 4700)]
    [InlineData("21", 0)]
    [InlineData("22", 0)]
    public void Reads_only_the_time_actor_action_and_cast_duration(string type, int duration)
    {
        var record = ActEntry.Parse(Encoding.UTF8.GetBytes(Line(type)));
        Assert.Equal(new ActEntry(Zero, 0x40001234, 45956, duration), record);
        Assert.Equal(new ActSignal(45956, 19167, 0x40001234, 232, duration), record!.Value.Resolve(19167, Zero + 232));
        Assert.Null(record.Value.Resolve(19167, Zero + 1501));
        Assert.Null(record.Value.Resolve(19167, Zero - 1));
        Assert.Null(record.Value.Resolve(0, Zero));
    }

    [Fact]
    public void OverlayPlugin_and_IINACT_deliver_the_same_numeric_cast_as_the_network_line()
    {
        var rawLine = Line().TrimEnd().Replace("Example NPC", "Enemy \"X\"");
        var line = rawLine.Split('|');
        var expected = new ActEntry(Zero, 0x40001234, 45956, 4700);
        foreach (var packet in new object[] { new { type = "LogLine", line, rawLine },
                     new { rawLine, type = "LogLine" }, new { type = "LogLine", line } })
            Assert.Equal(expected, ActEntry.FromMessage(JsonSerializer.SerializeToUtf8Bytes(packet)));
    }

    [Fact]
    public void Ignores_imported_or_invalid_messages_even_if_they_contain_a_live_looking_line()
    {
        var rawLine = Line().TrimEnd();
        var fields = rawLine.Split('|');
        fields[3] = "Extra|field";
        foreach (var packet in new object[] { new { type = "ImportedLogLines", rawLine },
                     new { type = "LogLine", rawLine, isImported = true }, new { type = "LogLine", isImport = true, rawLine },
                     new { type = "CombatData", rawLine }, new { rawLine }, new { type = "LogLine", line = fields },
                     new { type = "LogLine", rawLine = Line("00") }, new { type = "LogLine", rawLine = Line(source: "10001234") },
                     new { type = "LogLine", line = new[] { rawLine } }, new { type = "LogLine", rawLine = rawLine + new string('a', 8192) } })
            Assert.Null(ActEntry.FromMessage(JsonSerializer.SerializeToUtf8Bytes(packet)));

        var json = JsonSerializer.Serialize(new { type = "LogLine", rawLine });
        foreach (var message in new[] { json + "{}", json[..^1], "[{}]", "null", "", json[..^1] + ",\"type\":\"LogLine\"}",
                     json[..^1] + ",\"rawLine\":\"bad\"}", json.Replace("Example NPC", "\\uD800") })
            Assert.Null(ActEntry.FromMessage(Encoding.UTF8.GetBytes(message)));
    }

    [Fact]
    public void Ignores_chat_player_actions_malformed_and_partial_lines()
    {
        foreach (var text in new[] { Line("00"), Line("01"), Line("260"), Line(source: "10001234"),
                     Line(source: "E0000000"), Line(source: "4000XXXX"), Line(skill: "ZZ12"), Line(skill: "0"),
                     Line(duration: "0"), Line(duration: "-1"), Line(duration: "NaN"), Line(duration: "7s"),
                     Line(duration: "9999999"), Line()[..78], Line().Replace("2026-", "0000-"), "20|", "" })
            Assert.Null(ActEntry.Parse(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void Tail_skips_history_and_chat_reassembles_records_and_handles_rotation_and_truncation()
    {
        var received = new List<ActEntry>();
        using var tail = new ActTail(folder, Fight, received.Add);
        File.WriteAllText(Path.Combine(folder, "chat.log"), Line());
        Assert.False(tail.Poll(Zero));
        File.WriteAllText(PathOne, Line());
        Assert.True(tail.Poll(Zero + 2100));
        Assert.Empty(received);
        File.AppendAllText(PathOne, Line("00") + Line(skill: "ABCD") + Line()[..50]);
        tail.Poll(Zero + 2200);
        Assert.Empty(received);
        File.AppendAllText(PathOne, Line()[50..] + Line("22", "B377") + Line("22", "B377"));
        tail.Poll(Zero + 2300);
        Assert.Equal([45956u, 45943u], received.Select(x => x.ActionId));
        File.WriteAllText(PathOne, Line());
        tail.Poll(Zero + 2500);
        Assert.Equal(2, received.Count);
        string second = Path.Combine(folder, "Network_20260221.log");
        File.WriteAllText(second, Line());
        File.SetLastWriteTimeUtc(second, File.GetLastWriteTimeUtc(PathOne).AddSeconds(10));
        tail.Poll(Zero + 5100);
        File.AppendAllText(second, Line("21", "B384"));
        tail.Poll(Zero + 5200);
        Assert.Equal(3, received.Count);
        Assert.Equal(0, received[2].DurationMs);
    }

    [Fact]
    public void A_long_or_backlogged_record_cannot_be_reinterpreted_as_a_fresh_cast()
    {
        var received = new List<ActEntry>();
        using var tail = new ActTail(folder, Fight, received.Add);
        File.WriteAllText(PathOne, "");
        tail.Poll(Zero);
        File.AppendAllText(PathOne, new string('x', 9000));
        tail.Poll(Zero + 100);
        File.AppendAllText(PathOne, Line());
        tail.Poll(Zero + 200);
        Assert.Empty(received);
        File.AppendAllText(PathOne, new string('x', 1024 * 1024) + "\n" + Line());
        tail.Poll(Zero + 300);
        Assert.Empty(received);
        File.AppendAllText(PathOne, Line());
        tail.Poll(Zero + 400);
        Assert.Single(received);
    }

    [Fact]
    public async Task Watching_stops_cleanly_and_does_not_read_prior_pulls()
    {
        File.WriteAllText(PathOne, Line());
        var reader = new ActLog(Fight, folder);
        try
        {
            await Until(() => reader.State == ActState.Watching);
            Assert.False(reader.TryRead(out _));
            File.AppendAllText(PathOne, Line());
            await Until(() => reader.State == ActState.Delayed);
            File.AppendAllText(PathOne, Line(at: DateTimeOffset.UtcNow));
            ActEntry observed = default;
            await Until(() => reader.TryRead(out observed));
            Assert.Equal(45956u, observed.ActionId);
        }
        finally
        {
            reader.Dispose();
            reader.Dispose();
            await reader.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        }
        Assert.False(reader.TryRead(out _));
    }

    [Fact]
    public async Task Missing_ACT_folder_does_not_stop_the_plugin()
    {
        var reader = new ActLog(Fight, Path.Combine(folder, "missing"));
        try
        {
            await Until(() => reader.State == ActState.Unavailable);
            Assert.False(reader.TryRead(out _));
        }
        finally
        {
            reader.Dispose();
            await reader.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private static async Task Until(Func<bool> ready)
    {
        using var limit = new CancellationTokenSource(5000);
        while (!ready())
            await Task.Delay(20, limit.Token);
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(folder))
            File.Delete(file);
        Directory.Delete(folder);
    }
}
