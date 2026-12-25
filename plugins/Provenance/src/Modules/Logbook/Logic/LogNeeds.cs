using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>An item the run can't get by itself: how many the missing entries need together, how many entries that is, and why.</summary>
internal sealed record LogNeed(uint ItemId, int Amount, int Entries, string Reason)
{
    /// <summary>What the player still has to get, with this many at hand.</summary>
    public int Short(int held) => Amount > held ? Amount - held : 0;
}

/// <summary>
/// Goes through the missing entries a few at a time and adds up what the run can't get for them, for the list shown before the start.
/// The lookup is asked as if the bags were empty: what is at hand is taken off when the list is shown, so it stays right as the bags change.
/// </summary>
/// <param name="missing">What an entry needs that the run can't get; null for an entry it can't work on yet anyway (level, gearset, master book).</param>
internal sealed class LogNeedScan(IReadOnlyList<LogEntry> entries, System.Func<LogEntry, IReadOnlyList<LogNeed>?> missing)
{
    private readonly Dictionary<uint, LogNeed> found = [];
    private int index;

    /// <summary>Looks at one more entry; the finished list once there is none left, those that hold back the most entries first.</summary>
    public IReadOnlyList<LogNeed>? Step()
    {
        if (index >= entries.Count) return found.Values.OrderByDescending(n => n.Entries).ThenBy(n => n.ItemId).ToList();
        foreach (var need in missing(entries[index++]) ?? [])
            found[need.ItemId] = found.TryGetValue(need.ItemId, out var before)
                ? before with { Amount = before.Amount + need.Amount, Entries = before.Entries + 1 } : need with { Entries = 1 };
        return null;
    }
}
