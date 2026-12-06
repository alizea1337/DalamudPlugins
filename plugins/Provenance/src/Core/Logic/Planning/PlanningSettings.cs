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
    bool EarnScrips)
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

/// <summary>Sees the planning settings change: each change is a new <see cref="Revision"/>.</summary>
public sealed class PlanningSettingsWatch
{
    private PlanningSettings? seen;

    /// <summary>How many times the settings changed since the first look.</summary>
    public int Revision { get; private set; }

    /// <summary>True when <paramref name="now"/> differs from the settings seen last; the first look is no change.</summary>
    public bool Changed(PlanningSettings now)
    {
        if (seen == now) return false;
        var first = seen == null;
        seen = now;
        if (first) return false;
        Revision++;
        return true;
    }
}
