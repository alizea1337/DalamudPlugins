using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Scrips;

/// <summary>A collectable the appraiser takes for scrips: who makes or gathers it, at what level, and what it pays.</summary>
/// <param name="Level">Job level needed to make or gather it (the higher of the appraiser's minimum and the recipe or node level).</param>
/// <param name="Currency">Scrip item id it pays.</param>
/// <param name="Tab">Job tab of the appraiser window (0-based).</param>
/// <param name="Crafted">Made by a crafter; otherwise gathered.</param>
public sealed record CollectableOption(
    uint ItemId, uint ClassJobId, int Level, uint Currency,
    int LowReward, int MidReward, int HighReward,
    int LowCollectability, int MidCollectability, int HighCollectability,
    int Tab, bool Crafted);

/// <summary>What to make or gather to earn enough of one scrip, and what it should pay.</summary>
/// <param name="Count">How many more to make or gather.</param>
/// <param name="Expected">What the round pays at least: the ones in the bags at their collectability, the new ones at the lowest reward.</param>
/// <param name="Held">Ones already in the bags that the appraiser takes: they count toward the scrips and are turned in with the new ones.</param>
public sealed record ScripTask(CollectableOption Option, int Count, int Expected, int Held = 0)
{
    /// <summary>Spare materials can extend a planned craft, within the room left for unstackable collectables.</summary>
    public int ExtraCrafts(int materialsFor, int spareSlots)
        => Count > 0 && Option.Crafted ? Math.Clamp(Math.Min(materialsFor, spareSlots), 0, 20) : 0;

    /// <summary>
    /// How many more crafts the round's own surplus covers: per ingredient, what the bags hold now less what they held when
    /// the round's gathering began, so the player's stock and the order's materials stay untouched. An ingredient with no
    /// count from then (null) allows none.
    /// </summary>
    /// <param name="asHeld">Ingredients that count as the bags hold them (crystals, when the run may use your stock).</param>
    public static int MaterialsForExtras(IEnumerable<(uint ItemId, int Amount)> ingredients, Func<uint, int> now,
        Func<uint, int?> atStart, Func<uint, bool> asHeld)
    {
        var crafts = int.MaxValue;
        foreach (var (id, amount) in ingredients)
        {
            var spare = asHeld(id) ? now(id) : atStart(id) is { } before ? now(id) - before : 0;
            crafts = Math.Min(crafts, Math.Max(0, spare) / Math.Max(1, amount));
        }
        return crafts == int.MaxValue ? 0 : crafts;
    }
}

/// <summary>Picks the collectable to earn missing scrips with. Pure, so it is tested without the game.</summary>
public static class ScripPlanner
{
    /// <summary>
    /// The quickest way to earn <paramref name="missing"/> of a scrip: the collectable that needs the
    /// fewest items made or gathered (counted at its lowest reward, so any collectable the appraiser takes at all
    /// covers it in one round), the lower level first on a tie because its materials and rotation are simpler.
    /// Only collectables the character's job is high enough for, and that <paramref name="usable"/> accepts.
    /// </summary>
    /// <param name="inBags">
    /// The collectability of each one of an item already in the bags (null: none). The appraiser takes those of the
    /// round's collectable with the new ones, so they count at what they pay; ones below its minimum don't count.
    /// </param>
    public static ScripTask? Plan(uint currency, int missing, IEnumerable<CollectableOption> options, Func<uint, int> jobLevel,
        Func<CollectableOption, bool>? usable = null, Func<uint, IReadOnlyList<int>>? inBags = null)
        => Candidates(currency, missing, options, jobLevel, usable, inBags).FirstOrDefault();

    /// <summary>Every usable way to earn the scrips, best first (see <see cref="Plan"/>), for a caller that weighs the materials too.</summary>
    public static IEnumerable<ScripTask> Candidates(uint currency, int missing, IEnumerable<CollectableOption> options, Func<uint, int> jobLevel,
        Func<CollectableOption, bool>? usable = null, Func<uint, IReadOnlyList<int>>? inBags = null)
    {
        if (missing <= 0) return Enumerable.Empty<ScripTask>();
        return options
            .Where(o => o.Currency == currency && o.LowReward > 0 && jobLevel(o.ClassJobId) >= o.Level && (usable?.Invoke(o) ?? true))
            .Select(o => Task(o, missing, inBags))
            .OrderBy(t => t.Count)
            .ThenBy(t => t.Option.Level)
            .ThenBy(t => t.Option.ItemId);
    }

    /// <summary>
    /// The collectable a run is already earning with, counted again for what's missing now (a setting changed the
    /// order): the same collectable, so the ones made so far still go to the appraiser, and those in the bags count
    /// toward what's missing. Null when that scrip is no longer short.
    /// </summary>
    public static ScripTask? Recount(ScripTask held, int missing, Func<uint, IReadOnlyList<int>>? inBags = null)
        => missing <= 0 ? null : Task(held.Option, missing, inBags);

    /// <summary>What one collectable at this collectability pays: the reward of the highest step it reaches, nothing below the minimum.</summary>
    public static int Reward(CollectableOption o, int collectability)
    {
        if (collectability < o.LowCollectability) return 0;
        if (o.HighReward > 0 && o.HighCollectability > 0 && collectability >= o.HighCollectability) return o.HighReward;
        if (o.MidReward > 0 && o.MidCollectability > 0 && collectability >= o.MidCollectability) return o.MidReward;
        return o.LowReward;
    }

    /// <summary>
    /// The plan for a round's collectables: each task's count made or gathered on top of what the bags hold. The ones
    /// in the bags are already taken off that count, so neither "Count ordered items I already have" nor what a run
    /// gained since it began takes them off again (they are scrips to turn in, not ordered items). Materials still
    /// count what's owned.
    /// </summary>
    public static Planning.Plan PlanRound(IEnumerable<ScripTask> tasks, Catalog.IGameCatalog catalog, IReadOnlyDictionary<uint, int> owned,
        Planning.PlannerOptions options)
    {
        var order = new Orders.Order { Name = "Scrips" };
        foreach (var t in tasks) order.Lines.Add(new Orders.OrderLine(t.Option.ItemId, t.Count, 0, false));
        return Planning.Planner.Build(order, catalog, owned, options with { CountOwnedTargets = false, TargetGained = null });
    }

    private static ScripTask Task(CollectableOption o, int missing, Func<uint, IReadOnlyList<int>>? inBags)
    {
        var held = (inBags?.Invoke(o.ItemId) ?? Array.Empty<int>()).Select(c => Reward(o, c)).Where(r => r > 0).ToList();
        var count = Count(o, Math.Max(0, missing - held.Sum()));
        return new ScripTask(o, count, held.Sum() + count * o.LowReward, held.Count);
    }

    private static int Count(CollectableOption o, int missing) => (missing + o.LowReward - 1) / o.LowReward;
}
