using System;

namespace Provenance.Core.Logic.Planning;

/// <summary>
/// The settings that change what a plan asks for: which owned items count (stock sources, ordered items already
/// owned), buying, bait and scrip earning. A plain value, so the plan service can see any of them change, whichever
/// page or command changed it, and work the plan out again.
/// </summary>
public readonly record struct PlanningSettings(
    bool StockInventory, bool StockSaddlebag, bool StockRetainers, bool CountFinishedItems,
    bool PreferVendor, uint VendorMaxPrice,
    bool FishForReduction, bool BuyBait, int SpareBait, bool VersatileLureFallback,
    bool EarnScrips, bool FishForScrips = false)
{
    /// <summary>The planner's choices that come straight from these settings; the rest of <paramref name="options"/> stays.</summary>
    public PlannerOptions ApplyTo(PlannerOptions options) => options with
    {
        CountOwnedTargets = CountFinishedItems,
        FishForReduction = FishForReduction,
        PreferVendor = PreferVendor,
        VendorMaxPrice = VendorMaxPrice,
        SpareBait = Math.Max(0, SpareBait),
    };
}

/// <summary>
/// Sees the planning settings change, once they have stayed put for a moment: typing a price into a box passes several
/// values on the way, and only the one it rests at is worth planning with.
/// </summary>
public sealed class PlanningSettingsWatch
{
    /// <summary>How long a changed value has to stay before it counts.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(0.5);

    private PlanningSettings? applied;
    private PlanningSettings? pending;
    private DateTime pendingSince;

    /// <summary>
    /// True once when <paramref name="now"/> differs from the settings last applied and has not changed for
    /// <see cref="Quiet"/>; the first look is no change, and a change undone before it settles is none either.
    /// </summary>
    public bool Settled(PlanningSettings now, DateTime at)
    {
        if (applied == null) { applied = now; return false; }
        if (now == applied) { pending = null; return false; }
        if (pending != now) { pending = now; pendingSince = at; return false; }
        if (at - pendingSince < Quiet) return false;
        applied = now;
        pending = null;
        return true;
    }
}

/// <summary>
/// The planning settings a run's current amounts were taken with. The run compares values, not a count of changes:
/// a setting changed and changed back leaves it as planned, and a stage that took its amounts from the rebuilt plan is
/// up to date.
/// </summary>
public sealed class PlannedSettings
{
    private PlanningSettings? taken;
    private bool noted;

    /// <summary>The run took its amounts from a plan built with these settings.</summary>
    public void Take(PlanningSettings settings)
    {
        taken = settings;
        noted = false;
    }

    /// <summary>The settings now differ from those the run's amounts were taken with.</summary>
    public bool OutOfDate(PlanningSettings now) => taken is { } t && t != now;

    /// <summary>True once while the run is out of date (more keystrokes in the same box don't say it again).</summary>
    public bool NoteDue(PlanningSettings now)
    {
        if (!OutOfDate(now)) { noted = false; return false; }
        if (noted) return false;
        noted = true;
        return true;
    }
}
