using System;

namespace Provenance.Core.Logic.Gathering;

/// <param name="Wait">Stand at the node until <paramref name="Need"/> GP is back.</param>
/// <param name="Need">GP to wait for (0 when going now).</param>
/// <param name="Budget">GP the rotation may plan with when going now.</param>
/// <param name="Skipped">The wait was skipped by the player's setting (GP was short of the full rotation).</param>
public readonly record struct CollectableGpChoice(bool Wait, int Need, int Budget, bool Skipped);

/// <summary>Before a regular collectable node: wait for the full rotation's GP, or gather now with what there is.</summary>
public static class CollectableGpDecision
{
    public static CollectableGpChoice Decide(bool skipWait, int gp, int maxGp, bool reserveKept, int spendable)
    {
        var budget = Math.Max(0, Math.Min(gp, spendable));
        var need = GpBudget.Need(maxGp);
        if (reserveKept || need <= 0 || gp >= need) return new CollectableGpChoice(false, 0, budget, false);
        return skipWait ? new CollectableGpChoice(false, 0, budget, true) : new CollectableGpChoice(true, need, 0, false);
    }
}
