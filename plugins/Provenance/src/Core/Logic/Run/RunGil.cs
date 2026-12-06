using System;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// What the run going now may still spend under the Security tab's gil limit, for the travel code, which knows no run (a teleport within
/// the zone the teleport choice weighs is held to it): the limit less what the bags have lost since the run started, as the runs reckon
/// their own spending. No run, or the limit off: no limit. Watched every frame by the plugin; the bags are read only when a run starts.
/// </summary>
public sealed class RunGil
{
    private long? start;

    /// <summary>Each frame: whether a run is going; <paramref name="gil"/> reads the bags (only when a run starts).</summary>
    public void Watch(bool running, Func<long> gil)
    {
        if (!running) start = null;
        else start ??= gil();
    }

    /// <summary>The gil left under <paramref name="limit"/> with <paramref name="gilNow"/> in the bags; null without a run or a limit.</summary>
    public long? Left(int limit, long gilNow) => limit <= 0 || start is not { } at ? null : Math.Max(0, limit - (at - gilNow));
}
