using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>
/// Materials whose node a batch used up before it had enough. The node comes back, so the entries that need one aren't given up: they
/// go again after a batch that got something recorded, or after <see cref="Rest"/> when there is no other work. A material that stays away for
/// <see cref="EmptyRounds"/> batches in a row, with nothing made from it and no more of it in the bags, is given up after all.
/// </summary>
internal sealed class LogNodeRest
{
    /// <summary>In the 0.60.0 report the node was back on every later visit, the soonest four minutes after the last.</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromMinutes(5);
    public const int EmptyRounds = 3;

    private readonly Dictionary<uint, (DateTimeOffset Until, int Empty, int Held)> items = [];

    /// <summary>
    /// The game recorded an entry: every rest ends, the time that took is what a node needs to come back. A batch that failed at once took
    /// no time and ends none.
    /// </summary>
    public void Recorded()
    {
        foreach (var (item, rest) in items.ToList()) items[item] = rest with { Until = default };
    }

    /// <summary>The batch under way used the item's node up. False when that was once too often: the item is given up.</summary>
    /// <param name="madeSome">At least one entry of the batch that needs the item was recorded.</param>
    /// <param name="held">How many of the item the bags hold now: more than the last time is progress too.</param>
    public bool Begin(uint item, bool madeSome, int held, DateTimeOffset now)
    {
        var before = items.TryGetValue(item, out var last);
        var empty = madeSome || before && held > last.Held ? 0 : last.Empty + 1;
        items[item] = (now + Rest, empty, held);
        return empty < EmptyRounds;
    }

    public bool Resting(uint item, DateTimeOffset now) => items.TryGetValue(item, out var rest) && now < rest.Until;

    /// <summary>The items not to go for now.</summary>
    public IEnumerable<uint> Now(DateTimeOffset now) => items.Keys.Where(item => Resting(item, now));

    /// <summary>When the last of these items' rests ends; null when none is resting.</summary>
    public DateTimeOffset? Until(IEnumerable<uint> of, DateTimeOffset now)
        => of.Where(item => Resting(item, now)).Select(item => (DateTimeOffset?)items[item].Until).Max();

    /// <summary>For the bug report.</summary>
    public IEnumerable<string> Describe()
        => items.Select(i => $"node used up: item {i.Key}, {(i.Value.Until != default ? $"rests until {i.Value.Until.LocalDateTime:HH:mm:ss}" : "may go again")}, {i.Value.Empty} batches in a row without it");

    public void Clear() => items.Clear();
}
