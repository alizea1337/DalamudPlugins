using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>An item the run can't get by itself: how many the missing entries need together, how many entries that is, and why.</summary>
/// <param name="Once">One copy serves every entry (a book is read once).</param>
internal sealed record LogNeed(uint ItemId, int Amount, int Entries, string Reason, bool Once = false)
{
    /// <summary>What the player still has to get, with this many at hand.</summary>
    public int Short(int held) => Amount > held ? Amount - held : 0;
}

/// <summary>
/// What is at hand while the entries are asked one after the other, as a run would make them: what one uses up isn't there for the next,
/// and what it makes too much of is. An entry whose own craft already went into another costs nothing more.
/// </summary>
/// <param name="pay">Told what an entry buys with scrips and how many, so the next one doesn't count on the same scrips.</param>
internal sealed class LogNeedStock(IReadOnlyDictionary<uint, int> held, System.Action<uint, int>? pay = null)
{
    /// <summary>The books and tomes bought for the entries so far: read once, they serve every entry.</summary>
    private readonly Dictionary<uint, int> books = [];
    private readonly Dictionary<uint, int> left = new(held);
    /// <summary>Made for the entries so far and not used up, with what the run couldn't get for it.</summary>
    private readonly Dictionary<uint, (int Count, IReadOnlyList<LogNeed> Missed)> made = [];
    private readonly Dictionary<uint, IReadOnlyList<LogNeed>> crafted = [];

    /// <summary>How many of an item at hand went into the entries so far.</summary>
    public int Taken(uint item) => held.GetValueOrDefault(item) - left.GetValueOrDefault(item);

    /// <summary>
    /// What an entry needs that the run can't get. Planned with empty bags first; then a need is dropped that what is at hand makes unnecessary
    /// (the finished part it would go into). What is at hand of the item itself is taken off later, once for all entries. An amount of 0:
    /// the entry needs it too, but another entry's amount covers it.
    /// </summary>
    public IReadOnlyList<LogNeed> Of(uint recipe, System.Func<IReadOnlyDictionary<uint, int>, Plan> plan, string noReason)
    {
        var bare = plan(books);
        if (bare.Missing.Count == 0 && !bare.Lines.Any(l => l.WillBuy)) return [];
        if (crafted.TryGetValue(recipe, out var before)) return before;
        var others = left.Keys.Union(made.Keys).Union(books.Keys).Where(id => bare.Missing.All(l => l.ItemId != id))
            .ToDictionary(id => id, id => left.GetValueOrDefault(id) + made.GetValueOrDefault(id).Count + books.GetValueOrDefault(id));
        var with = plan(others);
        var needs = with.Missing.Select(l => new LogNeed(l.ItemId, l.MissingBait > 0 ? l.MissingBait : l.Remaining, 1,
            l.ManualReason ?? noReason, l.Supply == Supply.Learn)).ToList();
        foreach (var line in with.Lines)
        {
            if (line.WillBuy) pay?.Invoke(line.ItemId, line.Remaining);
            if (line.WillBuy && line.Supply == Supply.Learn) books[line.ItemId] = 1;
            if (line.Supply == Supply.Learn || line.FromStock <= 0) continue;
            foreach (var need in Use(line.ItemId, System.Math.Min(line.FromStock, line.Needed)))
                if (needs.All(n => n.ItemId != need.ItemId)) needs.Add(need);
        }
        var missed = needs.Select(n => n with { Amount = 0 }).ToList();
        foreach (var line in with.Lines.Where(l => l.Supply == Supply.Craft && l.Crafts > 0))
        {
            crafted[line.Recipe!.RecipeId] = missed;
            // The entry's own item stays in the bags as well.
            if (line.Produced - (line.IsTarget ? 0 : line.Remaining) is > 0 and var over)
                made[line.ItemId] = (made.GetValueOrDefault(line.ItemId).Count + over, missed);
        }
        return needs;
    }

    /// <summary>Takes a material: what was at hand first, then what the entries before made; then what that was short of counts here too.</summary>
    private IReadOnlyList<LogNeed> Use(uint item, int count)
    {
        var own = System.Math.Min(count, left.GetValueOrDefault(item));
        if (own > 0) left[item] -= own;
        if (count == own || !made.TryGetValue(item, out var from)) return [];
        made[item] = (System.Math.Max(0, from.Count - (count - own)), from.Missed);
        return from.Missed;
    }
}

/// <summary>
/// Goes through the missing entries a few at a time and adds up what the run can't get for them, for the list shown before the start.
/// The lookup is asked as if the bags were empty: what is at hand is taken off when the list is shown, so it stays right as the bags change.
/// </summary>
/// <param name="missing">What an entry needs that the run can't get; null for an entry it can't work on yet anyway (level, gearset, master book).</param>
/// <param name="taken">How many of an item at hand other entries use up: those can't be taken off the list's amount as well.</param>
internal sealed class LogNeedScan(IReadOnlyList<LogEntry> entries, System.Func<LogEntry, IReadOnlyList<LogNeed>?> missing,
    System.Func<uint, int>? taken = null)
{
    private readonly Dictionary<uint, LogNeed> found = [];
    private int index;

    /// <summary>Looks at one more entry; the finished list once there is none left, those that hold back the most entries first.</summary>
    public IReadOnlyList<LogNeed>? Step()
    {
        if (index >= entries.Count)
            return found.Values.Select(n => n.Once ? n : n with { Amount = n.Amount + (taken?.Invoke(n.ItemId) ?? 0) })
                .OrderByDescending(n => n.Entries).ThenBy(n => n.ItemId).ToList();
        foreach (var need in missing(entries[index++]) ?? [])
            found[need.ItemId] = found.TryGetValue(need.ItemId, out var before)
                ? before with { Amount = need.Once ? System.Math.Max(before.Amount, need.Amount) : before.Amount + need.Amount, Entries = before.Entries + 1 } : need with { Entries = 1 };
        return null;
    }
}
