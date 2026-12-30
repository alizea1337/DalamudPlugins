using System;

namespace Provenance.Core.Logic.Crafting;

internal enum CraftActionDecision { Wait, Ready, Stop, Result }

internal readonly record struct CraftSignal(uint Effect = 0, int Turns = 0, int? Stock = null, int? Cp = null);

/// <summary>One input at a time. A second step means someone else has already acted.</summary>
internal sealed class CraftActionGate(CraftResult receipt, int openingStep = 1)
{
    private int expected = -1;
    private DateTime? deadline;
    private bool stopped;
    private bool rejected;
    private CraftSignal before;
    private int expectedTurns, expectedCp;
    public uint Pending { get; private set; }

    public bool Begin(uint action, DateTime now, CraftSignal prior = default, CraftCondition? condition = null)
    {
        if (stopped || receipt.Outcome != CraftOutcome.Unknown || Pending != 0 || expected < 1 || deadline != null || action == 0) return false;
        if (CraftEffects.UsesDelineation(action) && prior.Stock is not > 0) return false;
        var move = RaphaelSim.FromId(action);
        expectedTurns = 0;
        if (move == SimAction.FinalAppraisal || prior.Effect != 0 && prior.Effect == CraftEffects.For(action))
        {
            if (move is not { } buff || prior.Cp is not { } cp || condition is not { } c || (uint)c > (uint)CraftCondition.Robust)
                return false;
            expectedTurns = RaphaelSim.BuffDuration(buff, c);
            // These buffs have no combo discount. The previous effect alone cannot prove a refresh.
            expectedCp = cp - RaphaelSim.CpCost(default, buff, c);
            if (expectedTurns == 0 || expectedCp < 0) return false;
        }
        before = prior;
        Pending = action;
        if (move is not { } a || RaphaelSim.UsesStep(a)) expected++;
        deadline = now.AddSeconds(6);
        return true;
    }

    // A false client return can still be followed by the terminal receipt. No step number
    // can prove who took the next action, so allow that receipt but never another input.
    public void Rejected() => rejected = true;

    public CraftActionDecision Observe(uint recipe, int step, DateTime now, bool locked = false, CraftSignal seen = default, bool open = true, bool queued = false)
    {
        if (stopped) return CraftActionDecision.Stop;
        // The last step often vanishes. The receipt still has to resolve before another craft may start.
        if (!open || receipt.Outcome != CraftOutcome.Unknown)
        {
            stopped = true;
            return CraftActionDecision.Result;
        }
        // A visible window can already be partway through a craft. Never adopt its step as the opening.
        var required = expected < 0 ? openingStep : expected;
        if (required < 1 || now >= deadline || recipe != 0 && !receipt.MatchesRecipe(recipe) || step > required) return Stop();
        if (rejected || locked || queued || recipe == 0 || step < required || Pending != 0 && !Applied(seen))
        {
            deadline ??= now.AddSeconds(6);
            return CraftActionDecision.Wait;
        }
        expected = step;
        deadline = null;
        Pending = 0;
        return CraftActionDecision.Ready;
    }

    private bool Applied(CraftSignal seen)
    {
        var required = CraftEffects.For(Pending);
        if (required == 0) return true;
        if (seen.Effect != required) return false;
        if (expectedTurns != 0 && (seen.Turns != expectedTurns || seen.Cp != expectedCp)) return false;
        return !CraftEffects.UsesDelineation(Pending) || seen.Stock == before.Stock - 1;
    }

    private CraftActionDecision Stop()
    {
        stopped = true;
        return CraftActionDecision.Stop;
    }
}

/// <summary>Effect identities used both when reading the craft and confirming an input.</summary>
internal static class CraftEffects
{
    internal const uint WasteNotStatus = 252, GreatStridesStatus = 254, WasteNot2Status = 257, ManipulationStatus = 1164,
        InnovationStatus = 2189, FinalAppraisalStatus = 2190, MuscleMemoryStatus = 2191, VenerationStatus = 2226, HeartAndSoulStatus = 2665,
        TrainedPerfectionStatus = 3813, SteadyHandStatus = 4839;

    public static bool UsesDelineation(uint action)
        => RaphaelSim.FromId(action) is SimAction.HeartAndSoul or SimAction.QuickInnovation;

    public static uint For(uint action) => RaphaelSim.FromId(action) switch
    {
        SimAction.WasteNot => WasteNotStatus,
        SimAction.WasteNot2 => WasteNot2Status,
        SimAction.GreatStrides => GreatStridesStatus,
        SimAction.Manipulation => ManipulationStatus,
        SimAction.Innovation or SimAction.QuickInnovation => InnovationStatus,
        SimAction.MuscleMemory => MuscleMemoryStatus,
        SimAction.FinalAppraisal => FinalAppraisalStatus,
        SimAction.Veneration => VenerationStatus,
        SimAction.HeartAndSoul => HeartAndSoulStatus,
        SimAction.TrainedPerfection => TrainedPerfectionStatus,
        SimAction.StellarSteadyHand => SteadyHandStatus,
        _ => 0
    };
}
