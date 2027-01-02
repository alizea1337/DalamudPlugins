using System.Net.WebSockets;
using System.Threading.Channels;

namespace MitReminder.Logic;

internal enum ActState { Off, Connecting, Connected, Received, Delayed, Retrying, Unavailable }

// One background reader per tracked pull. Only numeric events cross to the framework thread.
internal sealed class OverlaySync : IDisposable
{
    private volatile ChannelReader<ActEntry>? incoming;
    private readonly CancellationTokenSource stop = new();
    private volatile ActState state = ActState.Connecting;
    public ActState State => stop.IsCancellationRequested ? ActState.Off : state;
    internal Task Completion { get; }

    public OverlaySync(EncounterData data, int port)
    {
        Completion = Task.Run(() => Watch(data, port, stop.Token));
    }

    private async Task Watch(EncounterData data, int port, CancellationToken token)
    {
        try
        {
            var starts = data.Phases.SelectMany(p => p.Anchors).Select(a => a.ActionId).ToHashSet();
            var effects = data.Hits
                .Where(h => h.DataId != 0 && h.Branch == null && (!h.Uncertain || h.SyncEffect))
                .SelectMany(h => (h.Variants ?? []).Append(h.ActionId)).ToHashSet();
            int retry = 1;
            while (!token.IsCancellationRequested)
            {
                long attempt = Environment.TickCount64;
                try
                {
                    await Listen(port, starts, effects, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException or OperationCanceledException)
                {
                    incoming = null;
                    if (token.IsCancellationRequested)
                        return;
                    state = ActState.Retrying;
                    if (Environment.TickCount64 - attempt > 10000)
                        retry = 1;
                    await Task.Delay(TimeSpan.FromSeconds(retry), token).ConfigureAwait(false);
                    retry = Math.Min(8, retry * 2);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            incoming = null;
            // The optional feed must never stop boss tracking or print the contents of a message.
            state = ActState.Unavailable;
        }
    }

    private async Task Listen(int port, HashSet<uint> starts, HashSet<uint> effects, CancellationToken token)
    {
        await using var socket = new OverlaySocket();
        long started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await socket.Subscribe(port, token).ConfigureAwait(false);
        var events = Channel.CreateBounded<ActEntry>(new BoundedChannelOptions(32)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest
        });
        incoming = events.Reader;
        state = ActState.Connected;
        ActEntry? previous = null;
        while (!token.IsCancellationRequested)
        {
            if (await socket.Read().ConfigureAwait(false) is not { } entry || entry == previous ||
                !(entry.DurationMs > 0 ? starts : effects).Contains(entry.ActionId))
                continue;
            if (entry.UnixMs < started ||
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - entry.UnixMs is < 0 or > ActSignal.MaxAgeMs)
            {
                state = ActState.Delayed;
                continue;
            }
            previous = entry;
            state = ActState.Received;
            events.Writer.TryWrite(entry);
        }
    }

    public bool TryRead(out ActEntry entry)
    {
        entry = default;
        return !stop.IsCancellationRequested && incoming?.TryRead(out entry) == true;
    }

    public void Dispose()
    {
        if (!stop.IsCancellationRequested)
            _ = Stop();
    }

    private async Task Stop()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        await Completion.ConfigureAwait(false);
        stop.Dispose();
    }
}
