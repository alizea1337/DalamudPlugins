using System;

namespace Provenance.Core.Logic.Crafting;

/// <summary>Unknown includes unsupported rotations. AtRisk has a failing condition sequence despite passing on Normal.</summary>
public enum RotationVerdict { Unknown, NormalFailure, AtRisk, Guaranteed }

/// <summary>Completed quality, including the starting amount. Null if unfinished or not established.</summary>
public readonly record struct RotationProof(RotationVerdict Verdict, int? NormalQuality, int? MinimumQuality);

/// <summary>
/// Checks one fixed rotation from a Normal opening without reactions, rerolls or Material Miracle.
/// Bounded work on the calling thread: at most five simulated uses per action and no branching tree.
/// </summary>
public static class RotationSafety
{
    private const int MaxActions = 128;

    public static RotationProof Check(RaphaelSolution solution, int conditionMask, int requiredQuality)
    {
        if (!solution.Simulable || solution.Sim is not { } settings || solution.Actions.Count > MaxActions ||
            settings.MaxProgress <= 0 || settings.MaxDurability <= 0 || solution.MaxQuality > ushort.MaxValue ||
            solution.InitialQuality > solution.MaxQuality)
            return default;
        Span<SimAction> actions = stackalloc SimAction[solution.Actions.Count];
        var normal = SimState.Start(settings);
        var used = 0;
        var uncertain = false;
        while (used < actions.Length && !normal.IsFinal(settings))
        {
            if (RaphaelSim.FromId(solution.Actions[used]) is not { } action) return default;
            // Appraisal under Primed may delay the finish. Do not certify it or disputed combos, rerolls and durations.
            uncertain |= action switch
            {
                SimAction.QuickInnovation or SimAction.FinalAppraisal => true,
                SimAction.StellarSteadyHand => normal.SteadyHand > 0 ||
                    normal.Combo != SimCombo.SynthesisBegin && Offers(conditionMask, CraftCondition.Primed),
                SimAction.AdvancedTouch => used > 0 && actions[used - 1] == SimAction.StandardTouch &&
                    normal.Combo != SimCombo.StandardTouch,
                _ => false,
            };
            if (!RaphaelSim.TryUse(normal, action, CraftCondition.Normal, settings, out normal)) return default;
            actions[used++] = action;
        }

        if (normal.Progress < settings.MaxProgress) return new(RotationVerdict.NormalFailure, null, null);
        var quality = Math.Min(solution.MaxQuality, solution.InitialQuality + normal.Quality);
        if (solution.FinalQuality >= 0 && quality != Math.Min(solution.MaxQuality, solution.FinalQuality)) return default;
        if (quality < requiredQuality) return new(RotationVerdict.NormalFailure, quality, null);

        var ordinary = conditionMask == CraftConditions.OrdinaryMask;
        if (uncertain || settings.BaseQuality < 2 || !CraftConditions.SupportedMask(conditionMask)
            || !ordinary && (Offers(conditionMask, CraftCondition.Excellent) || Offers(conditionMask, CraftCondition.Poor)))
            return new(RotationVerdict.Unknown, quality, null);
        var floor = ordinary
            ? Ordinary(settings, actions[..used])
            : Earliest(settings, actions[..used], conditionMask);
        if (floor is not { } worst) return new(RotationVerdict.AtRisk, quality, null);
        var minimum = Math.Min(solution.MaxQuality, solution.InitialQuality + worst);
        return new(minimum < requiredQuality ? RotationVerdict.AtRisk : RotationVerdict.Guaranteed, quality, minimum);
    }

    // Only the next condition and the least quality that reached it matter here. Ordinary
    // conditions never alter progress, buffs or costs, and each touch earns at least one
    // quality even on Poor. A spare Heart and Soul on Good can only help the valid Normal plan.
    private static int? Ordinary(SimSettings settings, ReadOnlySpan<SimAction> actions)
    {
        Span<SimState> states = stackalloc SimState[4];
        Span<SimState> next = stackalloc SimState[4];
        states[0] = SimState.Start(settings);
        var reached = 1;
        var minimum = int.MaxValue;
        foreach (var action in actions)
        {
            var pending = 0;
            for (var i = 0; i < states.Length; i++)
            {
                if ((reached & (1 << i)) == 0) continue;
                if (!RaphaelSim.TryUse(states[i], action, (CraftCondition)i, settings, out var end)) return null;
                if (end.IsFinal(settings))
                {
                    if (end.Progress < settings.MaxProgress) return null;
                    minimum = Math.Min(minimum, end.Quality);
                    continue;
                }
                for (var j = 0; j < next.Length; j++)
                {
                    if (RaphaelSim.UsesStep(action) ? !CraftConditions.CanFollow((CraftCondition)i, (CraftCondition)j) : i != j)
                        continue;
                    if ((pending & (1 << j)) == 0 || end.Quality < next[j].Quality)
                        next[j] = end;
                    pending |= 1 << j;
                }
            }
            if (pending == 0) return minimum;
            reached = pending;
            next.CopyTo(states);
        }
        return null;
    }

    // With no Poor roll the least quality at each prefix is the Normal prefix. Take the
    // earliest possible finish by rolling Malleable on progress actions and Primed on
    // Veneration. A half-strength Groundwork exhausts durability, so it can only occur at
    // the last step of the validated Normal plan. Muscle Memory opens on Normal.
    private static int? Earliest(SimSettings settings, ReadOnlySpan<SimAction> actions, int mask)
    {
        var primed = Offers(mask, CraftCondition.Primed);
        var malleable = Offers(mask, CraftCondition.Malleable);
        var fast = SimState.Start(settings);
        var longWasteNot = fast;
        foreach (var action in actions)
        {
            // Lower CP/durability costs and longer buffs can only help except that a longer
            // Waste Not can forbid Prudent actions. Also try this on the full-length route.
            if (primed && !longWasteNot.IsFinal(settings))
            {
                var extend = longWasteNot.Combo != SimCombo.SynthesisBegin && action is SimAction.WasteNot or SimAction.WasteNot2;
                if (!RaphaelSim.TryUse(longWasteNot, action, extend ? CraftCondition.Primed : CraftCondition.Normal, settings, out longWasteNot))
                    return null;
            }
            if (fast.IsFinal(settings)) continue;
            var condition = fast.Combo == SimCombo.SynthesisBegin ? CraftCondition.Normal
                : primed && action == SimAction.Veneration ? CraftCondition.Primed
                : malleable ? CraftCondition.Malleable : CraftCondition.Normal;
            if (!RaphaelSim.TryUse(fast, action, condition, settings, out fast)) return null;
        }
        return fast.Progress >= settings.MaxProgress ? fast.Quality : null;
    }

    private static bool Offers(int mask, CraftCondition condition) => (mask & (1 << (int)condition)) != 0;
}
