using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Planning;

public enum SourceKind { Craft, Gather, GatherTimed, Fish, Vendor, Drop, Reduce, Exchange, Elsewhere, Other }

/// <summary>One way to get an item: whether the plan took it, and the reason it was left out (or a note on the chosen one).</summary>
public sealed record SourceOption(SourceKind Kind, string Label, bool Chosen, string Reason)
{
    /// <summary>The text shown for it, built once: "Fishing: Fish needs ...", "Buying from a vendor (chosen): Sold for 50 gil".</summary>
    public string Line { get; } = (Chosen ? Label + " (" + L("chosen") + ")" : Label) + (Reason.Length > 0 ? ": " + Reason : "");
}

/// <summary>Every way the catalog knows to get an item, with the plan's choice marked and the reason each other way is not used.</summary>
public static class SourceOptions
{
    /// <param name="chosenRecipe">The recipe the planner picked, shown on the crafting line; the lowest-level one when not given.</param>
    /// <param name="preference">The way the order asked for; with <paramref name="preferenceWhyNot"/> set, that way is listed as not possible.</param>
    public static IReadOnlyList<SourceOption> For(uint itemId, IGameCatalog catalog, Supply chosen, PlannerOptions options, RecipeInfo? chosenRecipe = null,
        SourcePreference preference = SourcePreference.Auto, string? preferenceWhyNot = null)
    {
        var src = catalog.Sources(itemId);
        var picked = Kind(chosen);
        var list = new List<SourceOption>();

        var recipes = catalog.RecipesFor(itemId);
        if (recipes.Count > 0)
        {
            if (picked == SourceKind.Craft)
            {
                var r = chosenRecipe ?? recipes.OrderBy(x => x.Level).ThenBy(x => x.RecipeId).First();
                list.Add(new SourceOption(SourceKind.Craft, Label(SourceKind.Craft), true, L($"{r.Job.Abbreviation()} recipe, level {r.Level}")));
            }
            else
            {
                var easiest = recipes.OrderBy(x => x.Level).ThenBy(x => x.RecipeId).First();
                var why = options.RecipeBlocker?.Invoke(easiest);
                list.Add(Dropped(SourceKind.Craft, why, picked));
            }
        }

        Add(SourceKind.Gather, src.Has(Obtain.Gather), null);
        Add(SourceKind.GatherTimed, src.Has(Obtain.GatherTimed), null);
        Add(SourceKind.Fish, src.Has(Obtain.Fish), null);
        if (src.Has(Obtain.Vendor))
        {
            var why = options.VendorBlocker?.Invoke(itemId)
                ?? (Planner.VendorSells(src, options.VendorMaxPrice) ? null : Reasons.VendorCap(src.VendorPrice, options.VendorMaxPrice));
            if (picked == SourceKind.Vendor) list.Add(new SourceOption(SourceKind.Vendor, Label(SourceKind.Vendor), true, L($"Sold for {src.VendorPrice:N0} gil")));
            else list.Add(Dropped(SourceKind.Vendor, why, picked));
        }
        Add(SourceKind.Drop, src.Has(Obtain.Drop), null);
        if (src.Has(Obtain.Reduce))
        {
            var none = Reduction.Sources(catalog, itemId, options.FishForReduction).Count == 0;
            Add(SourceKind.Reduce, true, none ? Reasons.ReduceFish : null);
        }
        Add(SourceKind.Exchange, src.Has(Obtain.Exchange), null);

        if (src.Has(Obtain.Elsewhere))
            list.Add(new SourceOption(SourceKind.Elsewhere, Label(SourceKind.Elsewhere), false, Reasons.Elsewhere(src)));
        if (src.Has(Obtain.ReduceElsewhere))
            list.Add(new SourceOption(SourceKind.Elsewhere, L("Aetherial reduction (collectables a run can't get)"), false, Reasons.ReduceElsewhere(src)));
        foreach (var o in catalog.OtherSources(itemId))
            list.Add(new SourceOption(SourceKind.Other, Other(o.Way), false, Capital(Reasons.Describe(o))));
        if (preference != SourcePreference.Auto && preferenceWhyNot != null)
        {
            var kind = SourceChoice.Kind(preference);
            var reason = L($"not possible: {preferenceWhyNot}");
            var at = list.FindIndex(o => o.Kind == kind);
            if (at >= 0) list[at] = new SourceOption(kind, list[at].Label, false, reason);
            else list.Add(new SourceOption(kind, Label(kind), false, reason));
        }
        return list;

        void Add(SourceKind kind, bool has, string? why)
        {
            if (!has) return;
            list.Add(picked == kind ? new SourceOption(kind, Label(kind), true, "") : Dropped(kind, why, picked));
        }
    }

    private static SourceOption Dropped(SourceKind kind, string? why, SourceKind? picked)
        => new(kind, Label(kind), false, !string.IsNullOrEmpty(why) ? why
            : picked is { } p ? L($"{Label(p)} is used instead") : L("A run can't use it"));

    private static SourceKind? Kind(Supply s) => s switch
    {
        Supply.Craft => SourceKind.Craft,
        Supply.Gather => SourceKind.Gather,
        Supply.GatherTimed => SourceKind.GatherTimed,
        Supply.Fish => SourceKind.Fish,
        Supply.Vendor => SourceKind.Vendor,
        Supply.Drop => SourceKind.Drop,
        Supply.Reduce => SourceKind.Reduce,
        Supply.Exchange => SourceKind.Exchange,
        _ => null,
    };

    public static string Label(SourceKind kind) => kind switch
    {
        SourceKind.Craft => L("Crafting"),
        SourceKind.Gather => L("Gathering"),
        SourceKind.GatherTimed => L("Gathering at timed nodes"),
        SourceKind.Fish => L("Fishing"),
        SourceKind.Vendor => L("Buying from a vendor"),
        SourceKind.Drop => L("Monster drops"),
        SourceKind.Reduce => L("Aetherial reduction"),
        SourceKind.Exchange => L("Buying at a scrip exchange"),
        SourceKind.Elsewhere => L("Special content"),
        _ => L("Other ways"),
    };

    private static string Other(OtherWay way) => way switch
    {
        OtherWay.Shop => L("Other currency"),
        OtherWay.CompanySeals => L("Company seals"),
        OtherWay.Venture => L("Retainer ventures"),
        _ => L("Market board"),
    };

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
