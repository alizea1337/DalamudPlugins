using System;

namespace Provenance.Core.Logic.Gathering;

/// <summary>
/// Tells when an open node no longer reacts: the game refuses each click (bags that can't take the item), or a window never fills in.
/// Without it the gatherer clicks on for as long as the run lasts.
/// </summary>
internal sealed class NodeStall
{
    /// <summary>Longer than any row of actions that leaves the node as it is (six buffs before the first gather take about 15 s).</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(45);

    private (int Integrity, int Collectability, DateTime Since)? last;

    /// <summary>True once the node has shown the same for <see cref="Limit"/>.</summary>
    public bool Stuck(int integrity, int collectability, DateTime now)
    {
        if (last is not { } seen || seen.Integrity != integrity || seen.Collectability != collectability)
        {
            last = (integrity, collectability, now);
            return false;
        }
        return now - seen.Since >= Limit;
    }

    /// <summary>Another node, or the time in between didn't count (a pause).</summary>
    public void Reset() => last = null;
}
