using System;

namespace Provenance.Core.Logic.Run;

/// <summary>A pause that ends as soon as what comes next is there, and after its full time when that never shows.</summary>
internal sealed class ReadyWait
{
    private DateTime until;
    private Func<bool>? ready;

    /// <param name="seconds">The full time.</param>
    /// <param name="ready">What comes next is there. Null: the full time passes.</param>
    public void Begin(DateTime now, double seconds, Func<bool>? ready = null)
    {
        until = now.AddSeconds(seconds);
        this.ready = ready;
    }

    public void Clear()
    {
        until = default;
        ready = null;
    }

    public bool Over(DateTime now)
    {
        if (now < until && ready?.Invoke() != true) return false;
        Clear();
        return true;
    }
}
