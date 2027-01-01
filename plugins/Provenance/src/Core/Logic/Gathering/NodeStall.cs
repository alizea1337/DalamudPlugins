using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Gathering;

internal enum SlotAvailability { Ready, Wait, Missing }

/// <summary>
/// Tells when an open node no longer reacts: the game refuses each click (bags that can't take the item), or a window never fills in.
/// Without it the gatherer clicks on for as long as the run lasts.
/// </summary>
internal sealed class NodeStall
{
    /// <summary>Longer than any row of actions that leaves the node as it is (six buffs before the first gather take about 15 s).</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(45);

    /// <summary>Looks at the node come at least this often. Of a longer time in between (a busy game) only this much counts.</summary>
    private static readonly TimeSpan Between = TimeSpan.FromSeconds(3);

    private (int Integrity, int Collectability, DateTime Since, DateTime Seen)? last;
    private DateTime? missingSince;

    /// <summary>Allow a pinned timed window to fill in. Never take a different slot while it settles.</summary>
    public SlotAvailability TimedSlot(uint item, IReadOnlyList<GatherSlot> slots, DateTime now)
    {
        if (slots.FirstOrDefault(s => s.ItemId == item) is { } slot && slots.Count(s => s.ItemId == item) == 1
            && (slot.Yield > 0 || slot.Hidden || slot.Rare || slot.Collectable))
        {
            missingSince = null;
            return SlotAvailability.Ready;
        }
        missingSince ??= now;
        return now - missingSince >= TimeSpan.FromSeconds(3) ? SlotAvailability.Missing : SlotAvailability.Wait;
    }

    /// <summary>True once the node has shown the same for <see cref="Limit"/>.</summary>
    public bool Stuck(int integrity, int collectability, DateTime now)
    {
        if (last is not { } seen || seen.Integrity != integrity || seen.Collectability != collectability)
        {
            last = (integrity, collectability, now, now);
            return false;
        }
        var away = now - seen.Seen;
        seen = seen with { Seen = now, Since = away > Between ? seen.Since + away - Between : seen.Since };
        last = seen;
        return now - seen.Since >= Limit;
    }

    /// <summary>Another node, or the time in between didn't count (a pause).</summary>
    public void Reset()
    {
        last = null;
        missingSince = null;
    }
}
