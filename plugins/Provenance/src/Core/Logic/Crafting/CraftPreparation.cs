using System;
using System.Linq;

namespace Provenance.Core.Logic.Crafting;

internal enum CraftReadiness { EquipJob, Wait, UseRotation, PlanRotation, Unavailable }

/// <summary>Checks live stats before a recipe uses a rotation, including after a gathering window.</summary>
internal sealed class CraftPreparation
{
    private int[]? previous;
    private DateTime stableAt;
    private DateTime? started;

    public CraftReadiness Check(uint equippedJob, uint recipeJob, int[] stats, int[]? rotationStats, DateTime now)
    {
        if (equippedJob != 0 && equippedJob != recipeJob) return CraftReadiness.EquipJob;
        started ??= now;
        if (equippedJob == 0 || stats[0] <= 0)
            previous = null;
        else if (rotationStats != null && stats.SequenceEqual(rotationStats))
            return CraftReadiness.UseRotation;
        else if (previous == null || !stats.SequenceEqual(previous))
        {
            previous = stats;
            stableAt = now.AddSeconds(1.5);
        }
        else if (now >= stableAt)
            return CraftReadiness.PlanRotation;
        return now - started.Value >= TimeSpan.FromSeconds(15) ? CraftReadiness.Unavailable : CraftReadiness.Wait;
    }
}
