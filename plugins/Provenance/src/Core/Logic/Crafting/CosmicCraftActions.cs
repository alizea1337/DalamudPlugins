using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Crafting;

/// <summary>Charges lent by the active mission for one of its recipes. Its scoring tiers can list the same action.</summary>
public readonly record struct CosmicCraftActions(int SteadyHand, int MaterialMiracle)
{
    public const uint SteadyHandId = 46843;
    public const uint MiracleId = 41269;
    internal const double ReportMarginSeconds = 15;

    /// <summary>Reject unreadable clocks and deadlines left over from a different mission.</summary>
    internal static double? SecondsLeft(long endTimestamp, long serverNow, int timeLimitSeconds)
    {
        if (endTimestamp <= 0 || serverNow <= 0) return null;
        var left = endTimestamp - serverNow;
        if (left < -5 || timeLimitSeconds > 0 && left > timeLimitSeconds + 30L) return null;
        return Math.Max(0, left);
    }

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

    /// <summary>
    /// The charges a craft may plan with. <paramref name="granted"/> is the job's allowance (the mission's, on the Crafter
    /// page, whose batch follows refills: <paramref name="useLiveCharges"/>), <paramref name="spent"/> its uses this run;
    /// <paramref name="known"/> and <paramref name="uses"/> are the shared balance's (<see cref="SteadyHandBalance"/>).
    /// </summary>
    public static int Left(int granted, int spent, bool useLiveCharges, int? known, int uses)
    {
        var allowance = Allowance(granted, spent, useLiveCharges);
        if (allowance == 0) return 0;
        // With no count read this attempt: the Crafter page's allowance less every confirmed use; the Cosmic loop's
        // allowance already left out the uses before its crafts.
        return Remaining(allowance, known ?? (useLiveCharges ? Math.Max(0, granted - uses) : allowance));
    }

    /// <summary>
    /// The charges a running craft may still count on, from the duty action slot's own count (<paramref name="live"/>);
    /// null while the slot can't be read, as the balance can count a just-confirmed use twice for a moment and must not
    /// take a charge from the rotation then.
    /// </summary>
    public static int? SeenMidCraft(int granted, int spent, bool useLiveCharges, int live)
        => live < 0 ? null : Left(granted, spent, useLiveCharges, live, 0);

    /// <summary>The game is out of the action: the slot says none, or it can't be read and the balance says none.</summary>
    public static bool SteadyHandOut(int live, int balance) => live == 0 || live < 0 && balance <= 0;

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
    internal static bool ShouldCheck(int? submittedAt, bool react, int allowance, int plannedQuality, int cap)
        => submittedAt != null || react && allowance > 0 && plannedQuality >= 0 && plannedQuality < cap;

    public static MiracleDecision Decide(int? submittedAt, int charges, bool effect, bool ready, bool expired)
    {
        if (submittedAt is { } before)
            return effect || charges >= 0 && charges < before ? MiracleDecision.Confirmed
                : expired ? MiracleDecision.Skip : MiracleDecision.Wait;
        if (effect || charges == 0 || expired) return MiracleDecision.Skip;
        return ready && charges > 0 ? MiracleDecision.Use : MiracleDecision.Wait;
    }
}
