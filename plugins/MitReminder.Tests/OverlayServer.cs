using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MitReminder.Tests;

// Ephemeral loopback peer. No ACT install, HTTP URL reservation or fixed test port.
internal sealed class OverlayServer : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public CancellationToken Token => limit.Token;

    public OverlayServer() => listener.Start();

    public bool Pending => listener.Pending();

    public async Task Redirect(int port)
    {
        using var stream = new NetworkStream(await listener.AcceptSocketAsync(Token), ownsSocket: true);
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        while (await reader.ReadLineAsync(Token) is { Length: > 0 }) { }
        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 302 Found\r\n" +
            $"Location: http://127.0.0.1:{port}/ws\r\nContent-Length: 0\r\n\r\n"), Token);
    }

    public async Task<WebSocket> Accept()
    {
        var stream = new NetworkStream(await listener.AcceptSocketAsync(Token), ownsSocket: true);
        try
        {
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            if (await reader.ReadLineAsync(Token) != "GET /ws HTTP/1.1")
                throw new InvalidDataException("Expected a WebSocket request at /ws.");
            string? key = null;
            while (await reader.ReadLineAsync(Token) is { Length: > 0 } header)
                if (header.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                    key = header.Split(':', 2)[1].Trim();
            if (key == null)
                throw new InvalidDataException("Missing WebSocket key.");
            // RFC 6455 section 4.2.2 handshake.
            string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"), Token);
            return WebSocket.CreateFromStream(stream, true, null, Timeout.InfiniteTimeSpan);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public async Task<JsonElement> Request(WebSocket socket)
    {
        var bytes = new byte[1024];
        var message = await socket.ReceiveAsync(bytes.AsMemory(), Token);
        if (!message.EndOfMessage || message.MessageType != WebSocketMessageType.Text)
            throw new InvalidDataException("Expected a short text request.");
        return JsonSerializer.Deserialize<JsonElement>(bytes.AsSpan(0, message.Count));
    }

    public ValueTask Send(WebSocket socket, object value) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(value).AsMemory(), WebSocketMessageType.Text, true, Token);

    public void Dispose()
    {
        listener.Stop();
        limit.Cancel();
        limit.Dispose();
    }
}
