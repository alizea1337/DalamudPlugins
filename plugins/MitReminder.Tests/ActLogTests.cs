using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace MitReminder.Tests;

public sealed class ActLogTests
{
    private static readonly EncounterData Fight = EncounterData.For("M9S");
    private static readonly DateTimeOffset Stamp = new(2026, 2, 20, 12, 14, 17, TimeSpan.FromHours(1));
    private static readonly long Zero = Stamp.ToUnixTimeMilliseconds();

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

    [Theory]
    [InlineData("\r\n")]
    [InlineData("\n")]
    [InlineData("\r")]
    public void One_message_must_not_join_a_truncated_cast_to_another_line(string newline)
    {
        string cast = Line().TrimEnd();
        string truncated = cast[..cast.IndexOf("|0|0|0|0|", StringComparison.Ordinal)];
        string joined = truncated + "|" + newline + Line("00");
        foreach (var packet in new object[] { new { type = "LogLine", rawLine = joined },
                     new { type = "LogLine", line = joined.Split('|') },
                     new { type = "LogLine", rawLine = cast + newline + cast } })
            Assert.Null(ActEntry.FromMessage(JsonSerializer.SerializeToUtf8Bytes(packet)));
        Assert.NotNull(ActEntry.FromMessage(JsonSerializer.SerializeToUtf8Bytes(
            new { type = "LogLine", rawLine = cast + newline })));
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
    public async Task Subscribes_to_the_local_overlay_and_uses_a_fragmented_cast_for_timing()
    {
        using var server = new OverlayServer();
        using var sync = new OverlaySync(Fight, server.Port);
        using var socket = await Subscribe(server);
        await Until(() => sync.State == ActState.Connected);
        await server.Send(socket, new { type = "CombatData" });
        var rawLine = Line(at: DateTimeOffset.UtcNow).TrimEnd();
        var packet = JsonSerializer.SerializeToUtf8Bytes(new { type = "LogLine", line = rawLine.Split('|'), rawLine });
        await socket.SendAsync(packet.AsMemory(0, 17), WebSocketMessageType.Text, false, server.Token);
        Assert.False(sync.TryRead(out _));
        Assert.Equal(ActState.Connected, sync.State);
        await socket.SendAsync(packet.AsMemory(17), WebSocketMessageType.Text, true, server.Token);
        ActEntry observed = default;
        await Until(() => sync.TryRead(out observed));
        Assert.Equal(ActEntry.Parse(Encoding.UTF8.GetBytes(rawLine)), observed);
        Assert.Equal(ActState.Received, sync.State);
        var clock = new Timeline(Fight.Phases, Fight.Hits);
        clock.Begin(0);
        var signal = observed.Resolve(19167, observed.UnixMs + 400);
        Assert.NotNull(signal);
        Assert.Equal(new Position("P1", 5600, observed.ActorId), clock.Update(5700, [], [signal.Value]));
        Assert.True(clock.FromAct);
        Assert.Equal("Killer Voice", clock.LastSignal);
        sync.Dispose();
        sync.Dispose();
        await sync.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(ActState.Off, sync.State);
        Assert.False(sync.TryRead(out _));
        var close = await socket.ReceiveAsync(new byte[256].AsMemory(), server.Token);
        Assert.Equal(WebSocketMessageType.Close, close.MessageType);
        Assert.Equal(WebSocketCloseStatus.NormalClosure, socket.CloseStatus);
    }

    [Theory]
    [InlineData("9CC9")]
    [InlineData("9CCC")]
    public async Task A_websocket_cast_can_correct_Fall_of_Faith_and_keep_the_second_Burnished_Glory(string element)
    {
        var fru = EncounterData.For("FRU");
        using var server = new OverlayServer();
        using var sync = new OverlaySync(fru, server.Port);
        using var socket = await Subscribe(server);
        var rawLine = Line(skill: element, duration: "8.700", at: DateTimeOffset.UtcNow).TrimEnd();
        await server.Send(socket, new { type = "LogLine", line = rawLine.Split('|'), rawLine });
        ActEntry cast = default;
        await Until(() => sync.TryRead(out cast));

        var clock = new Timeline(fru.Phases, fru.Hits);
        clock.Begin(0);
        clock.Update(7500, [new BossCast(0x9CD4, 17819, cast.ActorId, 0, 6500)]);
        clock.Update(81700, [new BossCast(0x9CEA, 17819, cast.ActorId, 0, 5000)]);
        var signal = cast.Resolve(17819, cast.UnixMs + 200);
        Assert.NotNull(signal);
        clock.Update(93500, [], [signal.Value]);
        Assert.True(clock.FromAct);
        Assert.Equal(new Position("P1", 117050, cast.ActorId), clock.Update(117050, []));
        Assert.Equal(new Position("P1", 117100, cast.ActorId),
            clock.Update(117100, [new BossCast(0x9CEA, 17819, cast.ActorId, 0, 5000)]));
        Assert.False(clock.FromAct);
    }

    [Fact]
    public async Task Connection_check_requires_the_overlay_version_response_without_subscribing_to_logs()
    {
        using var server = new OverlayServer();
        var check = OverlaySocket.Test(server.Port, server.Token);
        using var socket = await server.Accept();
        var request = await server.Request(socket);
        Assert.Equal("getVersion", request.GetProperty("call").GetString());
        Assert.False(request.TryGetProperty("events", out _));
        int rseq = request.GetProperty("rseq").GetInt32();
        await server.Send(socket, new { rseq, version = "1.0.0" });
        Assert.True(await check);
        var close = await socket.ReceiveAsync(new byte[256].AsMemory(), server.Token);
        Assert.Equal(WebSocketMessageType.Close, close.MessageType);
        Assert.Equal(WebSocketCloseStatus.NormalClosure, socket.CloseStatus);
    }

    [Fact]
    public async Task Reconnects_and_subscribes_again_after_a_server_restart()
    {
        using var server = new OverlayServer();
        using var sync = new OverlaySync(Fight, server.Port);
        using (var first = await Subscribe(server))
        {
            await server.Send(first, new { type = "LogLine", rawLine = Line(at: DateTimeOffset.UtcNow) });
            await server.Send(first, new { type = "LogLine", rawLine = Line() });
            await Until(() => sync.State == ActState.Delayed);
            await first.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", server.Token);
        }
        await Until(() => sync.State == ActState.Retrying);
        Assert.False(sync.Completion.IsCompleted);
        Assert.False(sync.TryRead(out _));
        using var second = await Subscribe(server);
        var line = Line("22", "B377", at: DateTimeOffset.UtcNow).TrimEnd().Split('|');
        await server.Send(second, new { type = "LogLine", line });
        ActEntry effect = default;
        await Until(() => sync.TryRead(out effect));
        Assert.Equal(0xB377u, effect.ActionId);
        Assert.Equal(0, effect.DurationMs);
    }

    [Fact]
    public async Task Ignores_old_and_future_events_chat_wrong_actions_and_repeated_effects()
    {
        using var server = new OverlayServer();
        using var sync = new OverlaySync(Fight, server.Port);
        using var socket = await Subscribe(server);

        await server.Send(socket, new { type = "LogLine", rawLine = Line() });
        await Until(() => sync.State == ActState.Delayed);
        Assert.False(sync.TryRead(out _));

        var now = DateTimeOffset.UtcNow;
        foreach (var rawLine in new[] { Line(at: now.AddSeconds(5)), Line("00", at: now), Line(skill: "ABCD", at: now),
                     Line(at: now), Line("22", "B377", at: now), Line("22", "B377", at: now), Line("21", at: now) })
            await server.Send(socket, new { type = "LogLine", rawLine });
        var entries = new List<ActEntry>();
        await Until(() =>
        {
            while (sync.TryRead(out var entry))
                entries.Add(entry);
            return entries.Count >= 3;
        });
        Assert.Equal([45956u, 45943u, 45956u], entries.Select(x => x.ActionId));
        Assert.Equal([4700, 0, 0], entries.Select(x => x.DurationMs));
        Assert.Equal(ActState.Received, sync.State);
    }

    [Fact]
    public async Task A_fragmented_oversize_message_cannot_be_reinterpreted_as_a_fresh_cast()
    {
        using var server = new OverlayServer();
        using var sync = new OverlaySync(Fight, server.Port);
        using var socket = await Subscribe(server);
        await socket.SendAsync(new byte[32768].AsMemory(), WebSocketMessageType.Text, false, server.Token);
        await Until(() => sync.State == ActState.Retrying);
        Assert.False(sync.TryRead(out _));
        using var next = await Subscribe(server);
        await server.Send(next, new { type = "LogLine", rawLine = Line(at: DateTimeOffset.UtcNow) });
        ActEntry observed = default;
        await Until(() => sync.TryRead(out observed));
        Assert.Equal(45956u, observed.ActionId);
    }

    [Fact]
    public async Task A_missing_server_retries_without_blocking_shutdown()
    {
        int port;
        using (var server = new OverlayServer())
            port = server.Port;
        using var sync = new OverlaySync(Fight, port);
        await Until(() => sync.State == ActState.Retrying);
        Assert.False(sync.TryRead(out _));
        sync.Dispose();
        await sync.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(ActState.Off, sync.State);
    }

    [Fact]
    public async Task A_connection_check_rejects_the_wrong_reply_or_port()
    {
        using var server = new OverlayServer();
        foreach (var reply in new object[] { new { rseq = 2, version = "1" }, new { version = "1" },
                     new { rseq = 1, version = "" }, new { type = "LogLine", rawLine = Line() } })
        {
            var check = OverlaySocket.Test(server.Port, server.Token);
            using var socket = await server.Accept();
            await server.Request(socket);
            await server.Send(socket, reply);
            Assert.False(await check);
        }
        foreach (int port in new[] { 0, 65536, -1 })
            Assert.False(await OverlaySocket.Test(port, server.Token));
    }

    [Fact]
    public async Task The_overlay_cannot_redirect_the_client_to_another_port()
    {
        using var server = new OverlayServer();
        using var other = new OverlayServer();
        var check = OverlaySocket.Test(server.Port, server.Token);
        await server.Redirect(other.Port);
        Assert.False(await check.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(other.Pending);
    }

    [Fact]
    public async Task A_pending_connection_check_is_cancellable()
    {
        using var server = new OverlayServer();
        using var cancel = new CancellationTokenSource();
        var check = OverlaySocket.Test(server.Port, cancel.Token);
        using var socket = await server.Accept();
        await server.Request(socket);
        cancel.Cancel();
        Assert.False(await check.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    private static async Task<WebSocket> Subscribe(OverlayServer server)
    {
        var socket = await server.Accept();
        var request = await server.Request(socket);
        Assert.Equal("subscribe", request.GetProperty("call").GetString());
        Assert.Equal("LogLine", Assert.Single(request.GetProperty("events").EnumerateArray()).GetString());
        return socket;
    }

    private static async Task Until(Func<bool> ready)
    {
        using var limit = new CancellationTokenSource(5000);
        while (!ready())
            await Task.Delay(20, limit.Token);
    }
}
