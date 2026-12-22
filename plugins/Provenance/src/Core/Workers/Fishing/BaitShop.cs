using System;
using System.Collections.Generic;
using Provenance.Core.Data;

namespace Provenance.Core.Workers.Fishing;

/// <summary>
/// Where the fisher buys bait mid-run: a gil vendor under the price cap in a zone the character can get to,
/// chosen as the run's vendor stage does (<see cref="MaterialStops"/>).
/// Offers are remembered for a minute; finding them reads the teleport list.
/// </summary>
internal sealed class BaitShop
{
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(1);

    private readonly CoreContext core;
    private readonly Dictionary<uint, (DateTime At, VendorOffer? Offer)> offers = new();

    public BaitShop(CoreContext core) => this.core = core;

    public void Clear() => offers.Clear();

    /// <summary>The vendor to buy an item from, or null when no reachable gil vendor sells it under the cap.</summary>
    public VendorOffer? Offer(uint itemId)
    {
        if (itemId == 0) return null;
        if (offers.TryGetValue(itemId, out var known) && DateTime.UtcNow - known.At < Keep) return known.Offer;
        var offer = Find(itemId);
        offers[itemId] = (DateTime.UtcNow, offer);
        return offer;
    }

    private VendorOffer? Find(uint itemId)
        => core.Plans.Catalog == null ? null : MaterialStops.OtherVendor(core, itemId, new HashSet<uint>());
}
