using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Crafting;

/// <summary>Charges lent by the active mission for one of its recipes. Its scoring tiers can list the same action.</summary>
public readonly record struct CosmicCraftActions(int SteadyHand, int MaterialMiracle)
{
    public const uint SteadyHandId = 46843;
    public const uint MiracleId = 41269;

    public static CosmicCraftActions ForRecipe(uint recipe, IReadOnlyCollection<uint> recipes, IEnumerable<(uint Action, int Charges)> tiers)
    {
        if (recipe == 0 || !recipes.Contains(recipe)) return default;
        var steady = 0;
        var miracle = 0;
        foreach (var (action, charges) in tiers)
        {
            if (action == SteadyHandId) steady = Math.Max(steady, charges);
            if (action == MiracleId) miracle = Math.Max(miracle, charges);
        }
        return new(steady, miracle);
    }

    public static int Remaining(int granted, int live) => Math.Max(0, Math.Min(granted, live));

    // The expedition can set a total budget. A standalone batch follows the slot when mastery targets refill it.
    public static int Allowance(int granted, int spent, bool useLiveCharges)
        => useLiveCharges ? granted : Math.Max(0, granted - spent);

    public static SteadyHandConfirmation ConfirmSteadyHand(int before, int step, bool effect, bool expired)
        => before >= 0 && step == before + 1 && effect ? SteadyHandConfirmation.Applied
            : expired ? SteadyHandConfirmation.Unconfirmed : SteadyHandConfirmation.Wait;

    // Raphael only plans Rapid Synthesis, Hasty Touch and Daring Touch while Steady Hand guarantees success.
    public static bool CanUseAtCurrentStep(uint raphaelId, bool steadyHandActive)
        => steadyHandActive || raphaelId is not (100363 or 100355 or 100451);
}

public enum SteadyHandConfirmation { Wait, Applied, Unconfirmed }
public enum MiracleDecision { Wait, Use, Confirmed, Skip }

/// <summary>A submitted action takes no synthesis step. Wait for the game to acknowledge it before reacting to the new condition.</summary>
public static class MiracleOpening
{
    public static MiracleDecision Decide(int? submittedAt, int charges, bool effect, bool ready, bool expired)
    {
        if (submittedAt is { } before)
            return effect || charges >= 0 && charges < before ? MiracleDecision.Confirmed
                : expired ? MiracleDecision.Skip : MiracleDecision.Wait;
        if (effect || charges == 0 || expired) return MiracleDecision.Skip;
        return ready && charges > 0 ? MiracleDecision.Use : MiracleDecision.Wait;
    }
}
