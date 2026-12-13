using System;

namespace Provenance.Core.Logic.Timing;

/// <summary>Game windows follow server time. Retain the duration when passing a deadline to a local timer.</summary>
internal static class ScheduleClock
{
    public static DateTimeOffset At(long seconds, DateTimeOffset fallback)
        => seconds is >= 1_000_000_000 and < 253_370_764_800 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : fallback;

    // A cached absolute opening from a different clock can be in the future after a correction.
    public static bool Fresh(DateTimeOffset sample, DateTimeOffset now, TimeSpan elapsed, TimeSpan lifetime)
        => now >= sample && now - sample < lifetime && elapsed >= TimeSpan.Zero && elapsed < lifetime;

    public static DateTimeOffset? Translate(DateTimeOffset? deadline, DateTimeOffset from, DateTimeOffset to)
        => deadline == null || deadline == DateTimeOffset.MaxValue || deadline == DateTimeOffset.MinValue
            ? deadline : to + (deadline - from);
}
