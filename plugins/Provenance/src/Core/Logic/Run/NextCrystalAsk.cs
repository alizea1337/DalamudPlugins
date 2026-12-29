using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// The map knows no way to the goal from the crystal the trip has just used (one closed in under an air dome, on the wrong side of a
/// cliff): is there one from another of the zone's? The zone's map, which the character stands on by now, is asked for the way from each
/// of them, and only one it finds a way from is worth its fare: the shipped table can't tell (it knows nothing of a dome). Ticked on the
/// framework thread; the answer is waited for at most <see cref="TeleportAsk.MapWait"/> seconds.
/// </summary>
public sealed class NextCrystalAsk
{
    private readonly List<TeleportOption> asked;
    private readonly Task<IReadOnlyList<float?>?>? times;
    private readonly CancellationTokenSource cancel = new();
    private readonly double until;

    private NextCrystalAsk(List<TeleportOption> asked, Func<IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>?> estimate, double now)
    {
        this.asked = asked;
        until = now + TeleportAsk.MapWait;
        try { times = estimate(asked.Select(o => o.At!.Value).ToList(), cancel.Token); }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException) { times = null; }
    }

    /// <param name="used">The aetheryte the trip came out at, and one the character stands at: the map has answered for them.</param>
    /// <param name="spendable">The gil a teleport may cost.</param>
    /// <returns>Null where there is no other crystal to ask about.</returns>
    public static NextCrystalAsk? Start(IReadOnlyList<TeleportOption> options, Func<uint, bool> used, long spendable,
        Func<IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>?> estimate, double now)
    {
        var others = options.Where(o => o.At != null && o.Fee <= spendable && !used(o.Id)).ToList();
        return others.Count == 0 ? null : new NextCrystalAsk(others, estimate, now);
    }

    /// <summary>True once it is settled; <paramref name="next"/> is then the crystal with the quickest way, or null where the map found none.</summary>
    public bool Tick(double now, out TeleportOption? next)
    {
        next = null;
        if (times is { IsCompleted: false })
        {
            if (now < until) return false;
            Cancel();
            return true;
        }
        if (times is not { IsCompletedSuccessfully: true, Result: { } found }) return true;
        var quickest = float.PositiveInfinity;
        for (var i = 0; i < asked.Count && i < found.Count; i++)
        {
            if (found[i] is not { } seconds || !(seconds < quickest)) continue;
            quickest = seconds;
            next = asked[i];
        }
        return true;
    }

    /// <summary>The trip no longer needs the answer: the map's search still running is let go.</summary>
    public void Cancel()
    {
        if (!cancel.IsCancellationRequested) cancel.Cancel();
    }
}
