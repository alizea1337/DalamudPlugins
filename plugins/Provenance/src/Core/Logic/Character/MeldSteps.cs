using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Character;

public enum MeldStepKind { Keep, Remove, Meld }

/// <summary>
/// One thing to do on a piece, in the order the player does it. <see cref="Chance"/> is the success chance of a meld, or the
/// chance a removed materia comes back. <see cref="Advanced"/>: the slot is past the guaranteed ones.
/// </summary>
public sealed record MeldStep(MeldStepKind Kind, int Slot, uint ItemId, int Chance, bool Advanced);

/// <summary>New melds, removals and the new melds that are advanced, for one piece or a whole plan.</summary>
public readonly record struct MeldCount(int Melds, int Removals, int Advanced)
{
    public static MeldCount operator +(MeldCount a, MeldCount b) => new(a.Melds + b.Melds, a.Removals + b.Removals, a.Advanced + b.Advanced);
}

/// <summary>
/// One materia the plan melds: <see cref="Count"/> new melds, the failures its advanced melds can be expected to cost, and
/// how many removals return for certain (removed materia that may break doesn't count).
/// </summary>
public sealed record MateriaNeed(uint ItemId, int Count, double ExpectedExtra, int Returned)
{
    /// <summary>Expected failures, rounded up so the materia at hand covers them on average.</summary>
    public int Extra => (int)Math.Ceiling(ExpectedExtra - 1e-9);

    /// <summary>What to get on top of <paramref name="have"/>, counting the expected failures.</summary>
    public int ToGet(int have) => Math.Max(0, Count + Extra - Returned - have);
}

/// <summary>Turns a meld plan into the player's steps, counts and shopping list.</summary>
public static class MeldSteps
{
    /// <summary>The kept melds, then removals from the last slot back (the game removes the newest first), then melds in slot order.</summary>
    public static IReadOnlyList<MeldStep> Of(ItemMeldPlan item, IReadOnlyList<MeldMateria> choices)
    {
        var p = item.Piece;
        var steps = new List<MeldStep>();
        for (var i = 0; i < item.Kept; i++)
            steps.Add(new(MeldStepKind.Keep, i, p.Current[i], 100, i >= p.Guaranteed));
        for (var i = p.Current.Length - 1; i >= item.Kept; i--)
            steps.Add(new(MeldStepKind.Remove, i, p.Current[i], Find(choices, p.Current[i])?.ReturnRate ?? 100, i >= p.Guaranteed));
        for (var i = item.Kept; i < item.Melds.Length; i++)
            steps.Add(new(MeldStepKind.Meld, i, item.Melds[i], Find(choices, item.Melds[i])?.Chance(p, i) ?? 0, i >= p.Guaranteed));
        return steps;
    }

    public static MeldCount Count(ItemMeldPlan item)
        => new(item.Added, item.Removed, Enumerable.Range(item.Kept, item.Added).Count(i => i >= item.Piece.Guaranteed));

    public static MeldCount Count(IEnumerable<ItemMeldPlan> items) => items.Aggregate(default(MeldCount), (total, i) => total + Count(i));

    /// <summary>Each materia the plan melds, the one needed most first.</summary>
    public static IReadOnlyList<MateriaNeed> Shopping(IEnumerable<ItemMeldPlan> items, IReadOnlyList<MeldMateria> choices)
    {
        var count = new Dictionary<uint, int>();
        var extra = new Dictionary<uint, double>();
        var returned = new Dictionary<uint, int>();
        foreach (var step in items.SelectMany(i => Of(i, choices)))
        {
            if (step.Kind == MeldStepKind.Remove && step.Chance >= 100)
                returned[step.ItemId] = returned.GetValueOrDefault(step.ItemId) + 1;
            if (step.Kind != MeldStepKind.Meld) continue;
            count[step.ItemId] = count.GetValueOrDefault(step.ItemId) + 1;
            // Each try costs one materia; on average 100/p tries land one meld.
            if (step.Chance is > 0 and < 100) extra[step.ItemId] = extra.GetValueOrDefault(step.ItemId) + 100.0 / step.Chance - 1;
        }
        return count.Select(c => new MateriaNeed(c.Key, c.Value, extra.GetValueOrDefault(c.Key), returned.GetValueOrDefault(c.Key)))
            .OrderByDescending(n => n.Count + n.Extra).ThenBy(n => n.ItemId).ToList();
    }

    /// <summary>
    /// What the order still needs for the plan: for each materia short after <paramref name="have"/>, the amount to add on
    /// top of what <paramref name="onOrder"/> already asks for. A line big enough already gets nothing.
    /// </summary>
    public static IReadOnlyList<(uint ItemId, int Add)> ForOrder(IEnumerable<MateriaNeed> needs, IReadOnlyDictionary<uint, int> have,
        IReadOnlyDictionary<uint, int> onOrder)
        => needs.Select(n => (n.ItemId, Add: n.ToGet(have.GetValueOrDefault(n.ItemId)) - onOrder.GetValueOrDefault(n.ItemId)))
            .Where(c => c.Add > 0).ToList();

    /// <summary>
    /// The plan's materia counts moved since the check that read the gear (a meld or a removal in between), or that check
    /// counted none: the shopping list would be off until the character is checked again.
    /// </summary>
    public static bool Changed(IEnumerable<MateriaNeed> needs, IReadOnlyDictionary<uint, int>? atCheck, IReadOnlyDictionary<uint, int> now)
        => atCheck == null || needs.Any(n => atCheck.GetValueOrDefault(n.ItemId) != now.GetValueOrDefault(n.ItemId));

    private static MeldMateria? Find(IReadOnlyList<MeldMateria> choices, uint id) => choices.FirstOrDefault(m => m.ItemId == id);
}
