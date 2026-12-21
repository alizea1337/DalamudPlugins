namespace TableUI.Logic;

/// <summary>At most one calculation in flight. Only pass copied, managed match data.</summary>
internal sealed class Analysis<T> where T : class
{
    private Task<T>? work;
    private long? key;
    private long started;
    private T? result;
    public bool Expired { get; private set; }

    public void Invalidate() => key = null;

    public T? Get(long position, long now, Func<T> solve)
    {
        if (position != key)
        {
            if (work is { IsCompleted: false })
            {
                Expired = now - started >= 3000;
                return null;
            }
            key = position;
            result = null;
            started = now;
            Expired = false;
            work = Task.Run(solve);
            return null;
        }
        if (result != null) return result;
        if (now - started >= 3000) Expired = true;
        if (Expired || work is not { IsCompleted: true }) return null;
        return result = work.GetAwaiter().GetResult();
    }
}
