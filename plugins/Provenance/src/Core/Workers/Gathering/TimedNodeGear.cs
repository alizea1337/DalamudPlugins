using System;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Gathering;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers.Gathering;

/// <summary>Equip the node's job before teleporting and use Sneak before travelling in the node's zone.</summary>
internal sealed class TimedNodeGear
{
    private readonly TimedNodePreparation preparation = new();

    private static bool NeedsSneak(uint job, uint territory)
        => TimedNodePreparation.CanSneak(territory, Services.ClientState.TerritoryType, Services.Objects.LocalPlayer?.Level ?? 0)
            && !GatherActions.HasStatus(GatherActions.Sneak(job).Status);

    public static bool Ready(uint job, uint territory) => GameState.CurrentJob == job && !NeedsSneak(job, territory);

    public void Reset() => preparation.Reset();

    public bool Tick(uint job, uint territory, out string status, out string? failure)
    {
        var current = GameState.CurrentJob;
        var c = Services.Condition;
        var blocked = current == 0 || Services.Objects.LocalPlayer is not { IsDead: false } || GameState.AreaLoads.Loading || Scene.Busy
            || c[ConditionFlag.InCombat] || c[ConditionFlag.Casting] || c[ConditionFlag.Occupied] || c[ConditionFlag.OccupiedInQuestEvent]
            || c[ConditionFlag.Gathering] || c[ConditionFlag.ExecutingGatheringAction] || c[ConditionFlag.Fishing]
            || c[ConditionFlag.ExecutingCraftingAction] || Interact.IsOpen("Synthesis") || Interact.IsOpen("SynthesisSimple");
        var logOpen = current != job && (Interact.IsOpen("RecipeNote") || Interact.IsOpen("WKSRecipeNotebook"));
        var step = preparation.Next(DateTime.UtcNow, job, current, blocked || GameState.InCraftingStance && !logOpen,
            c[ConditionFlag.Mounted], NeedsSneak(job, territory));
        status = current != job ? L($"Changing to {ClassJobs.Abbreviation(job)}") : L("Getting ready to travel to the node");
        failure = null;
        switch (step)
        {
            case TimedNodeStep.Ready: return true;
            case TimedNodeStep.Dismount:
                status = current != job ? L("Dismounting to change gear") : L("Dismounting to use Sneak");
                Travel.GetOff();
                break;
            case TimedNodeStep.Equip:
                if (logOpen)
                {
                    status = L("Closing the crafting log to change gear");
                    Interact.Close("RecipeNote");
                    Interact.Close("WKSRecipeNotebook");
                    break;
                }
                var set = GameState.BestGearset(job);
                if (set < 0) failure = L($"No gearset saved for {ClassJobs.Abbreviation(job)}.");
                else GameState.EquipGearset(set);
                break;
            case TimedNodeStep.Sneak:
                status = L("Using Sneak before approaching the node");
                GatherActions.Use(GatherActions.Sneak(job).Action);
                break;
            case TimedNodeStep.TimedOut:
                failure = current != job ? L($"Couldn't change to {ClassJobs.Abbreviation(job)} for the timed node.")
                    : L("Couldn't get ready to approach the timed node. Check that you can move and use Sneak.");
                break;
        }
        return false;
    }
}
