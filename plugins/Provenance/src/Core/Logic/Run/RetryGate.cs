using System;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// A call to another plugin that may have to be made again and again (a hold something else keeps lifting, a call that
/// fails): at once the first time, then at most every <c>every</c>, and only the first try is worth a log line.
/// </summary>
public sealed class RetryGate(TimeSpan every)
{
    private DateTime next;
    private bool tried;

    /// <summary>A try may be made now.</summary>
    public bool Due(DateTime now) => now >= next;

    /// <summary>A try was made: the next waits. True for the first since the last <see cref="Reset"/> (log that one).</summary>
    public bool Tried(DateTime now)
    {
        next = now + every;
        var first = !tried;
        tried = true;
        return first;
    }

    /// <summary>The matter is settled: the next try goes at once and is logged again.</summary>
    public void Reset()
    {
        next = default;
        tried = false;
    }
}
