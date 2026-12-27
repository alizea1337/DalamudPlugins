using System.Threading.Channels;

namespace MitReminder.Logic;

internal enum ActState { Off, Waiting, Watching, Delayed, Unavailable }

// One reader per active pull. No game objects cross the worker boundary.
internal sealed class ActLog : IDisposable
{
    private readonly Channel<ActEntry> incoming = Channel.CreateBounded<ActEntry>(new BoundedChannelOptions(32)
    {
        SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly PeriodicTimer timer = new(TimeSpan.FromMilliseconds(100));
    private readonly long started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private volatile ActState state = ActState.Waiting;
    private volatile bool stopped;
    public ActState State => stopped ? ActState.Off : state;
    internal Task Completion { get; }

    public ActLog(EncounterData data, string? folder = null)
    {
        Completion = Task.Run(() => Watch(folder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Advanced Combat Tracker", "FFXIVLogs"), data));
    }

    private async Task Watch(string folder, EncounterData data)
    {
        try
        {
            using var tail = new ActTail(folder, data, Publish);
            while (!stopped)
            {
                try
                {
                    if (!tail.Poll(Environment.TickCount64))
                    {
                        if (state != ActState.Unavailable)
                            state = ActState.Waiting;
                    }
                    else if (state != ActState.Delayed)
                        state = ActState.Watching;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    tail.Close();
                    state = ActState.Unavailable;
                }
                if (!await timer.WaitForNextTickAsync().ConfigureAwait(false))
                    return;
            }
        }
        catch (Exception)
        {
            // ACT is optional. Do not write paths or file contents to the game log.
            state = ActState.Unavailable;
        }
    }

    private void Publish(ActEntry entry)
    {
        if (entry.UnixMs < started ||
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - entry.UnixMs is < 0 or > ActSignal.MaxAgeMs)
        {
            state = ActState.Delayed;
            return;
        }
        state = ActState.Watching;
        incoming.Writer.TryWrite(entry);
    }

    public bool TryRead(out ActEntry entry)
    {
        entry = default;
        return !stopped && incoming.Reader.TryRead(out entry);
    }

    public void Dispose()
    {
        stopped = true;
        timer.Dispose();
    }
}
