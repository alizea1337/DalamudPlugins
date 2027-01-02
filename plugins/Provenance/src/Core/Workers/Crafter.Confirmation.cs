using System;
using Dalamud.Game.ClientState.Conditions;
using ECommons;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Step = Provenance.Core.Logic.Crafting.CraftStep;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

internal sealed unsafe partial class Crafter
{
    private CraftActionGate? actionGate;

    // Read only what this action needs. A missing inventory is not evidence that the final delineation was used.
    private static CraftSignal Signal(uint action)
    {
        var effect = CraftEffects.For(action);
        if (effect == 0 || Services.Objects.LocalPlayer is not { } me) return default;
        int? stock = CraftEffects.UsesDelineation(action) && Data.Stock.BagsReady(verifyCollectables: true) ? GameState.Delineations : null;
        foreach (var status in me.StatusList)
            if (status.StatusId == effect) return new(effect, status.Param, stock, (int)me.CurrentCp);
        return new(Stock: stock, Cp: (int)me.CurrentCp);
    }

    private bool ReadyForCraftAction(AtkUnitBase* synth, out int stepIndex, out bool openingAction)
    {
        var now = DateTime.UtcNow;
        var open = synth != null && synth->IsVisible;
        var live = open && result is { Outcome: CraftOutcome.Unknown };
        // A missing value enters the same bounded wait as an unreadable step.
        stepIndex = live ? SynthesisStep.Read(synth) : -1;
        if (stepIndex > 0)
        {
            seenQuality = synth->AtkValues[9].Int;
            seenStep = stepIndex;
        }
        openingAction = actionIndex == 0 && !fallback && rotation.Count > 0;
        if (actionGate is not { } gate) { UnconfirmedAction(); return false; }
        var pendingAction = gate.Pending;
        var manager = ActionManager.Instance();
        var busy = !live || manager == null || Services.Condition[ConditionFlag.ExecutingCraftingAction] || !GenericHelpers.IsAddonReady(synth);
        var queued = manager != null && manager->ActionQueued;
        if (openingAction && !busy)
        {
            var (firstType, firstId) = CraftActions.For(rotation[0], Current!.Recipe.Job.ClassJobId());
            firstAction.Look(now - synthStarted, manager->AnimationLock, stepIndex == 1 && !queued && GameState.CanUse(firstType, firstId));
        }
        var locked = busy || manager->AnimationLock > 0;
        // A changed recipe or a skipped step still matters while the client is busy.
        var recipe = live ? ActiveRecipe() : 0u;
        var seen = locked || queued || pendingAction == 0 ? default : Signal(pendingAction);
        switch (gate.Observe(recipe, stepIndex, now, locked, seen, open, queued))
        {
            case CraftActionDecision.Result:
                if (replanning is { } gone)
                {
                    raphael.Server.GiveUp(gone.Id);
                    EndReplan("dropped (craft ended)");
                }
                Go(Step.WaitResult);
                return false;
            case CraftActionDecision.Wait:
                Wait(0.1);
                return false;
            case CraftActionDecision.Stop:
                DebugLog.Write("crafter", $"[!] last action {pendingAction}, recipe {recipe}, step {stepIndexBefore} to {stepIndex}, locked {locked}, queued {queued}, effect {seen.Effect}, stock {seen.Stock}");
                UnconfirmedAction();
                return false;
        }
        if (pendingAction != 0)
        {
            if (pendingAction == StellarSteadyHand)
            {
                SteadyHandUsed++;
                core.SteadyHand.Balance.Spent();
            }
            if (stall.Settled(now, stepIndexBefore, stepIndex, fallback)) { FailStalled(); return false; }
            deadline = default;
        }
        return true;
    }

    private void UnconfirmedAction()
        => Fail(L("Couldn't confirm the crafting step. Finish this craft manually and check your materials before starting again."), reviewResult: true);
}
