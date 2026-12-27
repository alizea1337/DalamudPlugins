using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>
/// Materials whose node a batch used up before it had enough. The node comes back, so the entries that need one aren't given up: they
/// go again after another batch, or after <see cref="Rest"/> when there is no other work. A material that stays away for
/// <see cref="EmptyRounds"/> batches in a row, with nothing made from it, is given up after all.
/// </summary>
internal sealed class LogNodeRest
{
    /// <summary>In the 0.60.0 report the node was back on every later visit, the soonest four minutes after the last.</summary>
    public static readonly TimeSpan Rest = TimeSpan.FromMinutes(5);
    public const int EmptyRounds = 3;

    private readonly Dictionary<uint, (DateTimeOffset Until, int Batch, int Empty)> items = [];
    /// <summary>Counts the batches begun: a rest ends with the next one.</summary>
    private int batch;

    public void BatchBegun() => batch++;

    /// <summary>The batch under way used the item's node up. False when that was once too often: the item is given up.</summary>
    /// <param name="madeSome">The batch could make at least one entry that needs the item.</param>
    public bool Begin(uint item, bool madeSome, DateTimeOffset now)
    {
        var empty = madeSome ? 0 : items.GetValueOrDefault(item).Empty + 1;
        items[item] = (now + Rest, batch, empty);
        return empty < EmptyRounds;
    }

    public bool Resting(uint item, DateTimeOffset now) => items.TryGetValue(item, out var rest) && rest.Batch == batch && now < rest.Until;

    /// <summary>The items not to go for now.</summary>
    public IEnumerable<uint> Now(DateTimeOffset now) => items.Keys.Where(item => Resting(item, now));

    /// <summary>When the last of these items' rests ends; null when none is resting.</summary>
    public DateTimeOffset? Until(IEnumerable<uint> of, DateTimeOffset now)
        => of.Where(item => Resting(item, now)).Select(item => (DateTimeOffset?)items[item].Until).Max();

    /// <summary>For the bug report.</summary>
    public IEnumerable<string> Describe()
        => items.Select(i => $"node used up: item {i.Key}, {(i.Value.Batch == batch ? $"rests until {i.Value.Until.LocalDateTime:HH:mm:ss}" : "may go again")}, {i.Value.Empty} batches in a row without it");

    public void Clear() => items.Clear();
}
