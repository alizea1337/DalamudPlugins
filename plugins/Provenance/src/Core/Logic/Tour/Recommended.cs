namespace Provenance.Core.Logic.Tour;

/// <summary>
/// The values the tour recommends: what "Use recommended" sets on each step, and what the "Recommended" tags point at.
/// Nothing is set until the player asks, except the safety ones, which a first settings file starts with
/// (<see cref="NewUser.GetsSafetyDefaults"/>).
/// </summary>
public static class Recommended
{
    // What you need
    public const bool PauseOtherPlugins = true;

    // Your character
    public const bool Chocobo = true;
    /// <summary>Attacker (BuddyAction row 6).</summary>
    public const uint ChocoboStance = 6;

    // Supplies
    public const int MinFreeSlots = 2;
    public const int RepairBelow = 20;
    public const bool WaitForCollectableGp = true;
    public const bool GatheringCordials = true;
    public const bool FishingCordials = true;
    public const bool Saddlebag = true;
    public const bool Retainers = true;

    // Safety
    public const bool StopWhenMoved = true;
    public const bool StopForGameMaster = true;
    public const bool StopWhenPlayerAppears = true;
    /// <summary>Off: a low character display limit hides players in busy places too, so it stops runs for nothing.</summary>
    public const bool StopForHiddenPlayer = false;
    public const bool DeclineTrades = true;
    public const bool TradesOnlyDuringRuns = true;
    /// <summary>Four hours: long enough for a big order, short enough that a run left alone doesn't go on all night.</summary>
    public const int MaxRunMinutes = 240;
    /// <summary>Far above what an order spends at vendors; there to catch a run buying far more than it should.</summary>
    public const int MaxGilPerRun = 500_000;

    // Interface
    public const bool ReduceMotion = false;
}
