using Provenance.Core.Logic.SavedPlaces;

namespace Provenance.Core.Logic.Tour;

/// <summary>
/// The values the tour recommends: what "Use recommended" sets on each step, and what the "Recommended" tags point at.
/// Nothing is set until the player asks, except the safety ones (the owner's picks), which a first settings file
/// starts with (<see cref="NewUser.GetsSafetyDefaults"/>).
/// </summary>
public static class Recommended
{
    // What you need
    public const bool PauseOtherPlugins = true;

    // Where the run crafts
    public const NoPlaceRule WhenNoPlace = NoPlaceRule.CraftWhereSafe;

    // Your character
    public const bool Chocobo = true;
    /// <summary>Attacker (BuddyAction row 6).</summary>
    public const uint ChocoboStance = 6;

    // Supplies
    public const int MinFreeSlots = 2;
    public const int RepairBelow = 20;
    public const Gathering.CollectableGpMode CollectableGp = Gathering.CollectableGpMode.WaitForFullRotation;
    public const bool GatheringCordials = true;
    public const bool FishingCordials = true;
    public const bool Saddlebag = true;
    public const bool Retainers = true;

    // Safety
    public const bool AdvancedUnstuck = true;
    public const int StuckSeconds = 5;
    public const bool StopWhenMoved = true;
    public const bool StopForGameMaster = true;
    /// <summary>Off: in busy places players log in or come back from a duty right next to you, which would stop runs for nothing.</summary>
    public const bool StopWhenPlayerAppears = false;
    public const bool StopForHiddenPlayer = true;
    /// <summary>What counts as close by for the player stops, in yalms.</summary>
    public const int NearbyYalms = 50;
    public const bool DeclineTrades = true;
    public const bool TradesOnlyDuringRuns = true;
    /// <summary>No time limit.</summary>
    public const int MaxRunMinutes = 0;
    /// <summary>No gil limit (the price cap per item still holds).</summary>
    public const int MaxGilPerRun = 0;
    public const int MaxKnockOuts = 3;

    /// <summary>The safety the tour recommends, as the Safety step talks about it.</summary>
    public static SafetySnapshot Safety { get; } = new()
    {
        StopWhenMoved = StopWhenMoved, StopForGameMaster = StopForGameMaster, StopWhenPlayerAppears = StopWhenPlayerAppears,
        StopForHiddenPlayer = StopForHiddenPlayer, NearbyYalms = NearbyYalms, DeclineTrades = DeclineTrades,
        TradesOnlyDuringRuns = TradesOnlyDuringRuns, MaxRunMinutes = MaxRunMinutes, MaxGil = MaxGilPerRun,
    };

    // Interface
    public const bool ReduceMotion = false;
    /// <summary>Normal: the settings file's TooltipSize, by number (that type isn't part of the rules).</summary>
    public const int TooltipSize = 1;
}
