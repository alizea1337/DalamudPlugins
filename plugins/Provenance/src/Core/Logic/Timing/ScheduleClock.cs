using System;

namespace Provenance.Core.Logic.Timing;

/// <summary>Game windows follow server time. Retain the duration when passing a deadline to a local timer.</summary>
internal static class ScheduleClock
{
    public static DateTimeOffset At(long seconds, DateTimeOffset fallback)
        => seconds is >= 1_000_000_000 and < 253_370_764_800 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : fallback;

    public static DateTimeOffset? Translate(DateTimeOffset? deadline, DateTimeOffset from, DateTimeOffset to)
        => deadline == null || deadline == DateTimeOffset.MaxValue || deadline == DateTimeOffset.MinValue
            ? deadline : to + (deadline - from);
}
