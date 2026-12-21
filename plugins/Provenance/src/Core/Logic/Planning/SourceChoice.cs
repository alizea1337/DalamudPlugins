using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Planning;

/// <summary>The way an order line's preference settles to: the way to use, or why the preference can't be followed.</summary>
/// <param name="Way">The way the preference asks for, when it is possible; null for automatic or when it is not possible.</param>
/// <param name="WhyNot">Why the preferred way is not possible (null when automatic or possible).</param>
public readonly record struct SourcePick(Supply? Way, string? WhyNot);

/// <summary>Decides whether an order line's "prefer to gather / buy / craft / hunt" can be followed for its item.</summary>
public static class SourceChoice
{
    /// <param name="recipeBlocker">Why the character can't use the item's recipe, when it has one and none is usable.</param>
    /// <param name="recipeUsable">A recipe the character can use exists.</param>
    /// <param name="hasRecipe">The item has any recipe.</param>
    /// <param name="knownSpawn">A monster that drops it has a known spawn (see <see cref="PlannerOptions.KnownSpawn"/>).</param>
    /// <param name="vendorBlocker">Why the vendors that have it don't sell it to this character yet (see <see cref="PlannerOptions.VendorBlocker"/>).</param>
    public static SourcePick Pick(SourcePreference preference, ItemSources src, bool hasRecipe, bool recipeUsable, string? recipeBlocker, uint vendorMaxPrice,
        bool knownSpawn = true, string? vendorBlocker = null)
    {
        switch (preference)
        {
            case SourcePreference.Gather:
                if (src.Has(Obtain.Gather)) return new(Supply.Gather, null);
                if (src.Has(Obtain.GatherTimed)) return new(Supply.GatherTimed, null);
                return new(null, L("no gathering node gives it"));
            case SourcePreference.Buy:
                if (vendorBlocker == null && Planner.VendorSells(src, vendorMaxPrice)) return new(Supply.Vendor, null);
                return new(null, vendorBlocker ?? (src.Has(Obtain.Vendor) ? Reasons.VendorCap(src.VendorPrice, vendorMaxPrice) : L("no gil vendor sells it")));
            case SourcePreference.Craft:
                if (recipeUsable) return new(Supply.Craft, null);
                return new(null, hasRecipe ? recipeBlocker ?? L("you can't use its recipe") : L("it has no recipe"));
            case SourcePreference.Hunt:
                // Whether a monster that drops it is within the combat job's reach is the run's start check (HuntBlocker).
                if (!src.Has(Obtain.Drop)) return new(null, L("no monster drops it"));
                return knownSpawn ? new(Supply.Drop, null) : new(null, L("no known spawn of a monster that drops it"));
            default:
                return new(null, null);
        }
    }

    /// <summary>
    /// Whether the line at <paramref name="index"/> among one item's lines (in order) asks for a way the plan won't follow: the first
    /// line that asks for something decides for the item (see <see cref="Planner"/>), so a later one asking for another way is overridden.
    /// </summary>
    public static bool Overridden(IReadOnlyList<SourcePreference> sources, int index)
    {
        if (sources[index] == SourcePreference.Auto) return false;
        for (var i = 0; i < index; i++)
            if (sources[i] != SourcePreference.Auto) return sources[i] != sources[index];
        return false;
    }

    /// <summary>The short note under a plan row when the preference could not be followed: "Prefers buying, not possible: no gil vendor sells it".</summary>
    public static string Note(SourcePreference preference, string whyNot) => preference switch
    {
        SourcePreference.Gather => L($"Prefers gathering, not possible: {whyNot}"),
        SourcePreference.Buy => L($"Prefers buying, not possible: {whyNot}"),
        SourcePreference.Hunt => L($"Prefers hunting, not possible: {whyNot}"),
        _ => L($"Prefers crafting, not possible: {whyNot}"),
    };

    public static SourceKind Kind(SourcePreference preference) => preference switch
    {
        SourcePreference.Gather => SourceKind.Gather,
        SourcePreference.Buy => SourceKind.Vendor,
        SourcePreference.Hunt => SourceKind.Drop,
        _ => SourceKind.Craft,
    };

    public static string Label(SourcePreference preference) => preference switch
    {
        SourcePreference.Gather => L("Gather"),
        SourcePreference.Buy => L("Buy"),
        SourcePreference.Craft => L("Craft"),
        SourcePreference.Hunt => L("Hunt"),
        _ => L("Auto"),
    };

    /// <summary>The preference after this one when its chip is clicked: automatic, gather, buy, craft, hunt, and round again.</summary>
    public static SourcePreference Next(SourcePreference preference) => preference switch
    {
        SourcePreference.Auto => SourcePreference.Gather,
        SourcePreference.Gather => SourcePreference.Buy,
        SourcePreference.Buy => SourcePreference.Craft,
        SourcePreference.Craft => SourcePreference.Hunt,
        _ => SourcePreference.Auto,
    };
}
