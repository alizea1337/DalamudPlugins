using System.Net.WebSockets;
using System.Text.Json;

namespace MitReminder.Logic;

// Modern OverlayPlugin and IINACT endpoint. Only a local port is configurable.
internal sealed class OverlaySocket : IAsyncDisposable
{
    public const int DefaultPort = 10501;
    public static bool ValidPort(int port) => port is >= 1 and <= 65535;
    public static string Address(int port) => $"ws://127.0.0.1:{port}/ws";

    private static readonly byte[] Subscription = """{"call":"subscribe","events":["LogLine"]}"""u8.ToArray();
    private readonly CancellationTokenSource deadline = new();
    private CancellationTokenRegistration shutdown;
    private Task? closing;
    private readonly HttpMessageInvoker http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false
    });
    private readonly ClientWebSocket socket = new();
    private readonly byte[] buffer = new byte[32768];

    public async Task Subscribe(int port, CancellationToken stop)
    {
        using (stop.Register(deadline.Cancel))
            await Open(port, Subscription).ConfigureAwait(false);
        // Cancelling ReceiveAsync directly aborts the socket. Send a close frame first on a wipe.
        shutdown = stop.Register(() => closing = Close());
    }

    // No LogLine subscription outside a tracked pull. Both APIs echo rseq on a getVersion reply.
    public static async Task<bool> Test(int port, CancellationToken token)
    {
        if (!ValidPort(port))
            return false;
        try
        {
            await using var peer = new OverlaySocket();
            using var abort = token.Register(peer.deadline.Cancel);
            await peer.Open(port, """{"call":"getVersion","rseq":1}"""u8.ToArray()).ConfigureAwait(false);
            int size = await peer.Receive().ConfigureAwait(false);
            using var reply = JsonDocument.Parse(peer.buffer.AsMemory(0, size),
                new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
            var root = reply.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("rseq", out var id) && id.ValueKind == JsonValueKind.Number &&
                id.TryGetInt32(out int sequence) && sequence == 1 &&
                root.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(version.GetString());
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException or
                                   OperationCanceledException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private async Task Open(int port, ReadOnlyMemory<byte> request)
    {
        if (!ValidPort(port))
            throw new ArgumentOutOfRangeException(nameof(port));
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        await socket.ConnectAsync(new Uri(Address(port)), http, deadline.Token).ConfigureAwait(false);
        await socket.SendAsync(request, WebSocketMessageType.Text, true, deadline.Token).ConfigureAwait(false);
    }

    public async ValueTask<ActEntry?> Read()
    {
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        int size = await Receive().ConfigureAwait(false);
        try { return ActEntry.FromMessage(buffer.AsSpan(0, size)); }
        finally { Array.Clear(buffer, 0, size); }
    }

    private async ValueTask<int> Receive()
    {
        int length = 0;
        while (length < buffer.Length)
        {
            var frame = await socket.ReceiveAsync(buffer.AsMemory(length), deadline.Token).ConfigureAwait(false);
            if (frame.MessageType != WebSocketMessageType.Text)
                throw new WebSocketException();
            length += frame.Count;
            if (frame.EndOfMessage)
                return length;
        }
        // Never reinterpret the end of an oversized message as a new event.
        throw new WebSocketException(WebSocketError.Faulted);
    }

    private async Task Close()
    {
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or InvalidOperationException)
        {
            // The server can disappear between checking its state and sending the close frame.
        }
        finally { deadline.Cancel(); }
    }

    public async ValueTask DisposeAsync()
    {
        // Wait for a concurrent stop callback to publish its close task before releasing the socket.
        await shutdown.DisposeAsync().ConfigureAwait(false);
        await (closing ?? Close()).ConfigureAwait(false);
        socket.Dispose();
        http.Dispose();
        deadline.Dispose();
        Array.Clear(buffer);
    }
}
