using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Planning;

/// <summary>
/// Why a run leaves an item to you: what the game offers for it, and whether the game or Provenance is the limit.
/// Items specific to an expedition point the player to its page.
/// </summary>
public static class Reasons
{
    /// <summary>When nothing at all is known about an item.</summary>
    public static string Unknown => L("Provenance knows no source for it: it isn't gathered, fished or sold anywhere, and no monster it has data for drops it");

    /// <summary>The reason for an item no way of a run gets.</summary>
    /// <param name="others">Ways a run doesn't take, from the catalog; the first two are named.</param>
    /// <param name="vendorBlocker">Why the vendors that have it don't sell it to this character yet (<see cref="PlannerOptions.VendorBlocker"/>).</param>
    public static string NoWay(ItemSources src, IReadOnlyList<OtherSource> others, uint vendorMaxPrice, string? vendorBlocker = null)
    {
        var elsewhere = src.Places & ~Place.OpenWorld;
        var main = vendorBlocker
            ?? (src.Has(Obtain.Vendor) ? VendorCap(src.VendorPrice, vendorMaxPrice)
            : src.Has(Obtain.Reduce) ? ReduceFish
            : src.Has(Obtain.ReduceElsewhere) ? ReduceElsewhere(src)
            : elsewhere != Place.None ? Elsewhere(src)
            : null);
        var also = others.Take(2).Select(Describe).ToList();
        if (main == null) return also.Count == 0 ? Unknown : Capital(string.Join("; ", also));
        return also.Count == 0 ? main : L($"{main}; also {string.Join("; ", also)}");
    }

    /// <summary>Why an item that is only reduced from fish is left to you.</summary>
    public static string ReduceFish => L("Only from aetherial reduction of fish, and fishing for reductions is off or the fish only bite in a time window or weather (Settings, Fishing)");

    /// <summary>Why an item reduced from collectables a run can't get is left to you.</summary>
    public static string ReduceElsewhere(ItemSources src)
    {
        var elsewhere = src.Places & ~Place.OpenWorld;
        return elsewhere != Place.None
            ? L($"Only from aetherial reduction of collectables gathered in {Places.Describe(elsewhere)}, {Limit(elsewhere)}")
            : L("Only from aetherial reduction of collectables a run can't get");
    }

    /// <summary>"Vendor price 12,000 gil is above your cap of 10,000 (Settings, General)".</summary>
    /// <remarks>The sentences are English, so their numbers are too ("12,000"), whatever language Windows is set to.</remarks>
    public static string VendorCap(uint price, uint cap)
        => L($"Vendor price {price:N0} gil is above your cap of {cap:N0} (Settings, General)");

    /// <summary>The expedition that can provide the item, or the particular content it requires.</summary>
    public static string Elsewhere(ItemSources src)
    {
        var ways = new List<string>(3);
        if (src.Has(Obtain.GatherElsewhere)) ways.Add(L("gathered"));
        if (src.Has(Obtain.FishElsewhere)) ways.Add(L("fished"));
        if (src.Has(Obtain.CraftElsewhere)) ways.Add(L("crafted"));
        var how = string.Join(L(" or "), ways);
        // Quest nodes and content that's gone only count when nothing else is left.
        var where = src.Places & ~Place.OpenWorld;
        if (where != Place.Other) where &= ~Place.Other;
        if (where == Place.Other)
            return ways.Count == 0
                ? L("Only from quests or content that's no longer in the game")
                : L($"Only {how} during quests or in content that's no longer in the game");
        return ways.Count == 0
            ? L($"Only from {Places.Describe(where)}, {Limit(where)}")
            : L($"Only {how} in {Places.Describe(where)}, {Limit(where)}");
    }

    /// <summary>A way a run doesn't take, as a clause: "sold for 3 Bicolor Gemstones by …, and Provenance doesn't spend them".</summary>
    public static string Describe(OtherSource o) => o.Way switch
    {
        OtherWay.Shop => o.Where.Length > 0 ? L($"sold for {o.Cost:N0} {o.Currency} by {o.Where}, and Provenance doesn't spend {o.CurrencyPlural}") : L($"sold for {o.Cost:N0} {o.Currency}, and Provenance doesn't spend {o.CurrencyPlural}"),
        OtherWay.CompanySeals => L($"sold for {o.Cost:N0} company seals at your Grand Company, and Provenance doesn't spend seals"),
        OtherWay.Venture => L("brought back by retainers on ventures, which Provenance doesn't send"),
        _ => L("sold by other players on the market board, which Provenance doesn't use"),
    };

    /// <summary>Whose limit it is: content Provenance doesn't do yet, or that a run can't reach at all.</summary>
    private static string Limit(Place where)
        => (where & ~(Place.Diadem | Place.CosmicExploration | Place.OceanFishing)) == Place.None
            ? L("available under Expeditions")
            : L("which a run can't go to");

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
