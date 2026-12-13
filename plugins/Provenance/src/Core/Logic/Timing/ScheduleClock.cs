using System;
using System.Threading;

namespace Provenance.Core.Logic.Timing;

/// <summary>Game windows follow server time. Retain the duration when passing a deadline to a local timer.</summary>
internal sealed class ScheduleClock
{
    private long? offset;
    private long published;

    // Framework thread only. A missing reading while loading keeps the offset, logout clears it.
    public void Sample(bool loggedIn, long seconds, DateTimeOffset local)
    {
        var pc = local.ToUnixTimeSeconds();
        if (!loggedIn) offset = null;
        else if (Valid(seconds)) offset = seconds - pc;
        Volatile.Write(ref published, pc + offset ?? 0);
    }

    public DateTimeOffset At(DateTimeOffset local)
    {
        var seconds = Volatile.Read(ref published);
        return Valid(seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds) : local;
    }

    private static bool Valid(long seconds) => seconds is >= 1_000_000_000 and < 253_370_764_800;

    // A cached absolute opening from a different clock can be in the future after a correction.
    public static bool Fresh(DateTimeOffset sample, DateTimeOffset now, TimeSpan elapsed, TimeSpan lifetime)
        => now >= sample && now - sample < lifetime && elapsed >= TimeSpan.Zero && elapsed < lifetime;

    public static DateTimeOffset? Translate(DateTimeOffset? deadline, DateTimeOffset from, DateTimeOffset to)
        => deadline == null || deadline == DateTimeOffset.MaxValue || deadline == DateTimeOffset.MinValue
            ? deadline : to + (deadline - from);
}
