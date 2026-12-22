using System;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// What the run going now may still spend under the Security tab's gil limit, for the travel code, which knows no run (every teleport within
/// the zone is held to it, the choice's and the rescue of a trip that is stuck): the limit less what the bags have lost since the run started, as the runs reckon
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

    /// <summary>
    /// What an in-zone teleport may cost: the gil left under the limit (<paramref name="limitLeft"/>, null: no limit), and never more than
    /// the bags hold (<paramref name="inBags"/>), so a teleport the game would refuse for want of gil isn't chosen.
    /// </summary>
    public static long Spendable(long? limitLeft, long inBags) => Math.Max(0, Math.Min(limitLeft ?? long.MaxValue, inBags));

    /// <summary>For a teleport to another zone that is held to the limit too (a trip for another plugin): it costs more than is left (<paramref name="limitLeft"/>, null: no limit).</summary>
    public static bool OverLimit(long? limitLeft, long price) => price > limitLeft;
}

/// <summary>What the travel code does after the game refused a teleport, its cast was cut short or its ticket question came to nothing (<see cref="TeleportRefusals"/>).</summary>
public enum TeleportRefusal { TryAgain, Walk, Fail }

/// <summary>A refused teleport: the teleport choice's within the zone is only a saving, so the trip walks on at once; any other is tried again until its deadline.</summary>
public static class TeleportRefusals
{
    public static TeleportRefusal After(bool inZoneChoice, bool pastDeadline)
        => inZoneChoice ? TeleportRefusal.Walk : pastDeadline ? TeleportRefusal.Fail : TeleportRefusal.TryAgain;
}
