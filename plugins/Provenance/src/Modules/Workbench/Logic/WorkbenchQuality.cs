using System;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;

namespace Provenance.Modules.Workbench.Logic;

/// <summary>Separate what the item needs from what the fixed rotation can reach without reacting.</summary>
internal readonly record struct WorkbenchQuality(FloorCheck Minimum, RotationProof Fixed, bool Expert)
{
    /// <summary>HQ odds assume the craft finishes and qualifies. Even full quality on Normal can fall on Poor.</summary>
    internal bool CanEstimateHq(int maxQuality)
        => Minimum is { State: FloorState.Ready, Risk: false } && !Expert && Fixed.MinimumQuality < maxQuality;

    internal static WorkbenchQuality Pending(RecipeInfo recipe, bool expired)
        => new(recipe.RequiredQuality > 0 ? new(expired ? FloorState.TimedOut : FloorState.Waiting, recipe)
            : new(FloorState.Ready), default, false);

    /// <summary>A healthy first craft doesn't clear a blocked part. Keep warnings once both checks pass.</summary>
    internal FloorCheck ForStart(FloorCheck batch)
    {
        if (Minimum.State is not (FloorState.Ready or FloorState.Waiting)) return Minimum;
        if (batch.State != FloorState.Ready) return batch;
        return Minimum.State == FloorState.Waiting || !batch.Risk ? Minimum : batch;
    }

    internal static WorkbenchQuality Assess(RecipeInfo recipe, int? target, RaphaelSolution? solution, int mask,
        bool react, bool allowExpertRisk)
    {
        var risk = react && allowExpertRisk;
        var minimum = CraftFloors.Assess(recipe, solution, mask, risk);
        if (solution == null || target == 0) return new(minimum, default, false);
        // Check the quality actually advertised for this rotation, even when the item needs less.
        var advertised = Math.Min(solution.FinalQuality, solution.MaxQuality);
        var proof = RotationSafety.Check(solution, mask, Math.Max(recipe.RequiredQuality, advertised));
        var expert = risk && minimum.State == FloorState.Ready && CraftGoal.UseExpert(recipe, solution, mask);
        return new(minimum, proof, expert);
    }
}
