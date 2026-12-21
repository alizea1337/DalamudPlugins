namespace Tenpai.Logic;

/// <summary>
/// Runs one look-ahead at a time off the framework thread. A new table cancels the old search, whose results are never
/// shown; <see cref="Finish"/> asks the current one to stop and hand back what it has.
/// </summary>
internal sealed class Thinker
{
    private sealed class Run
    {
        public readonly CancellationTokenSource Stop = new();
        public volatile Look? Latest;
        public volatile string? Failure;
    }

    private Run? run;
    private long? key;

    /// <summary>The look so far for this table, or null until the first batch. Starts a search when the table changed.</summary>
    public Look? Get(long position, Func<CancellationToken, Action<Look>, Look> think)
    {
        if (run == null || position != key)
        {
            run?.Stop.Cancel();
            key = position;
            var current = run = new Run();
            Task.Run(() =>
            {
                try { current.Latest = think(current.Stop.Token, look => current.Latest = look); }
                catch (Exception e) { current.Failure = e.GetType().Name; }
            });
            return null;
        }
        return run.Latest;
    }

    /// <summary>The kind of error when the search threw (the engine's own choice then stands), or null.</summary>
    public string? Failure => run?.Failure;
    public bool Failed => run?.Failure != null;

    public void Finish() => run?.Stop.Cancel();

    public void Invalidate()
    {
        run?.Stop.Cancel();
        run = null;
        key = null;
    }
}
