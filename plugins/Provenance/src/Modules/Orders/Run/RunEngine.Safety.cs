using System;
using Dalamud.Game.ClientState.Conditions;
using ECommons;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;

namespace Provenance.Modules.Orders.Run;

// The order run: knock-outs and duties.
internal sealed partial class RunEngine
{
    /// <summary>
    /// Knocked out: accept a raise or return to the home point, then carry on where the run was. After
    /// three knock-outs the run stops.
    /// </summary>
    private unsafe bool HandleKnockOut(bool dead)
    {
        if (dead)
        {
            if (!knockedOut)
            {
                knockedOut = true;
                knockedOutAt = DateTime.UtcNow;
                knockOuts++;
                Gather.Pause();
                if (Stage == RunStage.Gather) Fish.Pause();
                CancelNodeTrip();
                Vnav.Stop();
                if (knockOuts > MaxKnockOuts)
                {
                    Stop($"Knocked out {knockOuts} times; stopping.", true, now: true);
                    return true;
                }
                Headline = "Knocked out";
                Add($"Knocked out ({knockOuts} of {MaxKnockOuts}); getting back up, then carrying on.", true);
            }
            // Give a party member a moment to raise, then take whatever the game offers (raise or home point).
            if (DateTime.UtcNow - knockedOutAt > TimeSpan.FromSeconds(4)
                && GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectYesno", out var yesno) && GenericHelpers.IsAddonReady(yesno))
                new AddonMaster.SelectYesno((nint)yesno).Yes();
            return true;
        }
        if (!knockedOut) return false;
        if (revivedAt == default) revivedAt = DateTime.UtcNow;
        if (Services.Condition[ConditionFlag.BetweenAreas] || DateTime.UtcNow - revivedAt < TimeSpan.FromSeconds(4)) return true;
        knockedOut = false;
        revivedAt = default;
        Add("Back up; carrying on.", false);
        if (Phase == RunPhase.Running && Stage == RunStage.Gather && !craftingBetween) HandBackToGathering(log: false);
        else if (Stage == RunStage.ToSpot && !Home.BeginSpot(toSpot ?? core.Config.CraftingSpot, toSpot?.Kind == CraftingSpotKind.OpenWorld && toSpot.Aetheryte == 0 && toSpot != core.Config.CraftingSpot ? 8f : 1.5f)) StartCrafting(); // up again: the trip starts over from here
        return false;
    }

    /// <summary>A duty pop takes over: pause gathering, fishing or crafting, carry on once the duty is over.</summary>
    private bool HandleDuty()
    {
        var inDuty = Services.Condition[ConditionFlag.BoundByDuty] || Services.Condition[ConditionFlag.BoundByDuty56];
        if (inDuty && !pausedForDuty)
        {
            pausedForDuty = true;
            Gather.Pause();
            if (Stage == RunStage.Gather) Fish.Pause();
            CancelNodeTrip();
            Headline = "Paused for a duty";
            Add("Duty started; the run waits until it ends.", false);
            return true;
        }
        if (!pausedForDuty) return false;
        if (inDuty) return true;
        pausedForDuty = false;
        Add("Duty over; carrying on.", false);
        if (Phase == RunPhase.Running && Stage == RunStage.Gather && !craftingBetween) HandBackToGathering(log: false);
        else if (Stage == RunStage.ToSpot && !Home.BeginSpot(toSpot ?? core.Config.CraftingSpot, toSpot?.Kind == CraftingSpotKind.OpenWorld && toSpot.Aetheryte == 0 && toSpot != core.Config.CraftingSpot ? 8f : 1.5f)) StartCrafting(); // back from the duty: the trip starts over from here
        return false;
    }
}
