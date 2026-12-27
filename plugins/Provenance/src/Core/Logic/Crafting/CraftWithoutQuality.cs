using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// Rotations that add no quality, for crafts that want none. Raphael's fastest rotation may use Delicate Synthesis, which also adds
/// quality: far above a recipe one step fills it, and the item comes out HQ. The game's equipment picker takes an HQ piece
/// for the player only when the run crafted it (<see cref="GearIngredient"/>), so a part that goes into a later recipe's
/// equipment slot, and the parts made for it (HQ ones would start it with quality), get rotations that add none: fewer HQ
/// pieces, fewer questions.
/// </summary>
public static class CraftWithoutQuality
{
    /// <summary>
    /// The same rotation with every Delicate Synthesis swapped for Careful Synthesis, ending at the first step that finishes
    /// the craft, when the simulator shows it finishes with no quality added; null when there is nothing to swap, the
    /// rotation adds quality some other way, the simulator can't follow it, or a swap wouldn't finish. Careful Synthesis is
    /// learnt before Delicate Synthesis, costs less CP and never moves progress less, so no other stand-in is needed.
    /// </summary>
    public static RaphaelSolution? WithoutQuality(RaphaelSolution solution)
    {
        if (solution.Sim is not { } sim || Swap(sim, SimState.Start(sim), solution.Actions) is not { } ids) return null;
        return solution with { Actions = ids, FinalQuality = Math.Max(0, solution.InitialQuality) };
    }

    /// <summary>
    /// <see cref="WithoutQuality"/> for the rest of a craft Raphael re-planned mid-way (after the game refused an action):
    /// the swapped actions from <paramref name="from"/> on, or null as there.
    /// </summary>
    public static List<uint>? TailWithoutQuality(SimSettings sim, SimState from, IReadOnlyList<uint> tail) => Swap(sim, from, tail);

    private static List<uint>? Swap(SimSettings sim, SimState from, IReadOnlyList<uint> rotation)
    {
        if (RaphaelSim.FromIds(rotation) is not { } actions || !actions.Contains(SimAction.DelicateSynthesis)) return null;
        for (var i = 0; i < actions.Count; i++)
        {
            if (actions[i] != SimAction.DelicateSynthesis) continue;
            var trial = new List<SimAction>(actions) { [i] = SimAction.CarefulSynthesis };
            if (Finish(sim, from, trial) is not { } finished) return null;
            actions = finished.Actions;
        }
        return Finish(sim, from, actions) is { } plain && plain.End.Quality == from.Quality ? plain.Actions.ConvertAll(RaphaelSim.Id) : null;
    }

    /// <summary>The rotation up to the step that finishes the craft, and the state there; null when it can't be played or doesn't finish.</summary>
    private static (List<SimAction> Actions, SimState End)? Finish(SimSettings sim, SimState state, List<SimAction> actions)
    {
        for (var i = 0; i < actions.Count; i++)
        {
            if (!RaphaelSim.TryUse(state, actions[i], CraftCondition.Normal, sim, out state)) return null;
            if (state.Progress >= sim.MaxProgress) return (actions.GetRange(0, i + 1), state);
            if (state.Durability == 0) return null;
        }
        return null;
    }

    /// <summary>
    /// The items of the queued recipes that must get no quality: each piece a queued recipe takes in its equipment slot,
    /// when a queued recipe makes it, and every queued part below it.
    /// </summary>
    /// <param name="equipmentIngredient">The piece of equipment a recipe takes as an ingredient; 0 when it takes none.</param>
    /// <param name="laterEquipment">Equipment that recipes outside the queue take (the rest of the Crafting Log): made without quality too.</param>
    public static IReadOnlySet<uint> PartsWithoutQuality(IReadOnlyList<RecipeInfo> queued, Func<RecipeInfo, uint> equipmentIngredient,
        IReadOnlySet<uint>? laterEquipment = null)
    {
        var makers = new Dictionary<uint, RecipeInfo>();
        foreach (var recipe in queued) makers.TryAdd(recipe.ItemId, recipe);
        var parts = new HashSet<uint>();
        var open = new Stack<uint>(queued.Select(equipmentIngredient).Where(makers.ContainsKey));
        if (laterEquipment != null)
            foreach (var item in makers.Keys.Where(laterEquipment.Contains)) open.Push(item);
        while (open.TryPop(out var item))
        {
            if (!parts.Add(item)) continue;
            foreach (var ingredient in makers[item].Ingredients)
                if (makers.ContainsKey(ingredient.ItemId)) open.Push(ingredient.ItemId);
        }
        return parts;
    }
}
