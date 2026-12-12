using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Planning;

/// <summary>The way an order line's preference settles to: the way to use, or why the preference can't be followed.</summary>
/// <param name="Way">The way the preference asks for, when it is possible; null for automatic or when it is not possible.</param>
/// <param name="WhyNot">Why the preferred way is not possible (null when automatic or possible).</param>
public readonly record struct SourcePick(Supply? Way, string? WhyNot);

/// <summary>Decides whether an order line's "prefer to gather / buy / craft" can be followed for its item.</summary>
public static class SourceChoice
{
    /// <param name="recipeBlocker">Why the character can't use the item's recipe, when it has one and none is usable.</param>
    /// <param name="recipeUsable">A recipe the character can use exists.</param>
    /// <param name="hasRecipe">The item has any recipe.</param>
    public static SourcePick Pick(SourcePreference preference, ItemSources src, bool hasRecipe, bool recipeUsable, string? recipeBlocker, uint vendorMaxPrice)
    {
        switch (preference)
        {
            case SourcePreference.Gather:
                if (src.Has(Obtain.Gather)) return new(Supply.Gather, null);
                if (src.Has(Obtain.GatherTimed)) return new(Supply.GatherTimed, null);
                return new(null, L("no gathering node gives it"));
            case SourcePreference.Buy:
                if (Planner.VendorSells(src, vendorMaxPrice)) return new(Supply.Vendor, null);
                return new(null, src.Has(Obtain.Vendor) ? Reasons.VendorCap(src.VendorPrice, vendorMaxPrice) : L("no gil vendor sells it"));
            case SourcePreference.Craft:
                if (recipeUsable) return new(Supply.Craft, null);
                return new(null, hasRecipe ? recipeBlocker ?? L("you can't use its recipe") : L("it has no recipe"));
            default:
                return new(null, null);
        }
    }

    /// <summary>The short note under a plan row when the preference could not be followed: "Prefers buying, not possible: no gil vendor sells it".</summary>
    public static string Note(SourcePreference preference, string whyNot) => preference switch
    {
        SourcePreference.Gather => L($"Prefers gathering, not possible: {whyNot}"),
        SourcePreference.Buy => L($"Prefers buying, not possible: {whyNot}"),
        _ => L($"Prefers crafting, not possible: {whyNot}"),
    };

    public static SourceKind Kind(SourcePreference preference) => preference switch
    {
        SourcePreference.Gather => SourceKind.Gather,
        SourcePreference.Buy => SourceKind.Vendor,
        _ => SourceKind.Craft,
    };

    public static string Label(SourcePreference preference) => preference switch
    {
        SourcePreference.Gather => L("Gather"),
        SourcePreference.Buy => L("Buy"),
        SourcePreference.Craft => L("Craft"),
        _ => L("Auto"),
    };
}
