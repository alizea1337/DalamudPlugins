using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>An item the run can't get by itself: how many the missing entries need together, how many entries that is, and why.</summary>
/// <param name="Once">One copy serves every entry (a book is read once).</param>
internal sealed record LogNeed(uint ItemId, int Amount, int Entries, string Reason, bool Once = false)
{
    /// <summary>
    /// What an entry needs that the run can't get. Planned with empty bags; then a need is dropped that what is at hand makes unnecessary
    /// (the finished part it would go into). What is at hand of the item itself is taken off later, once for all entries.
    /// </summary>
    /// <param name="take">Told which finished parts this entry uses up, so the next one doesn't count on the same ones.</param>
    public static IReadOnlyList<LogNeed> Of(System.Func<IReadOnlyDictionary<uint, int>, Plan> plan, IReadOnlyDictionary<uint, int> held, string noReason,
        System.Action<uint, int>? take = null)
    {
        var missing = plan(new Dictionary<uint, int>()).Missing.ToList();
        if (missing.Count == 0) return [];
        var others = held.Where(h => missing.All(l => l.ItemId != h.Key)).ToDictionary(h => h.Key, h => h.Value);
        var with = plan(others);
        foreach (var part in with.Lines.Where(l => l.Supply == Supply.Craft && l.FromStock > 0)) take?.Invoke(part.ItemId, System.Math.Min(part.FromStock, part.Needed));
        return with.Missing.Select(l => new LogNeed(l.ItemId, l.MissingBait > 0 ? l.MissingBait : l.Remaining, 1,
            l.ManualReason ?? noReason, l.Supply == Supply.Learn)).ToList();
    }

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
                ? before with { Amount = need.Once ? System.Math.Max(before.Amount, need.Amount) : before.Amount + need.Amount, Entries = before.Entries + 1 } : need with { Entries = 1 };
        return null;
    }
}
