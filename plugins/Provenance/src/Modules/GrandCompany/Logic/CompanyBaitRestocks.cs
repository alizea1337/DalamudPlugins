using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Planning;

namespace Provenance.Modules.GrandCompany.Logic;

/// <summary>The fisher can return to an exchange three times per bait, spending only currency in hand.</summary>
internal sealed class CompanyBaitRestocks
{
    private readonly Dictionary<uint, int> trips = [];
    public uint Pending { get; private set; }

    public bool CanRequest(uint bait, int affordable) => affordable > 0 && trips.GetValueOrDefault(bait) < 3;

    public void Request(uint bait)
    {
        Pending = bait;
        trips[bait] = trips.GetValueOrDefault(bait) + 1;
    }

    public int ToBuy(uint bait, int estimated, int inBags, int affordable) =>
        inBags > 0 || (Pending != bait && !CanRequest(bait, affordable)) ? 0 : Math.Min(estimated, affordable);

    /// <summary>A bait quantity estimates casts. Even a single cast in hand or within the budget can land the fish.</summary>
    public PlannerOptions ForPlan(PlannerOptions options, Func<uint, (int Affordable, string Vendor)?> offer, Func<uint, int> inBags)
    {
        var exchangeBaits = new Dictionary<uint, string>();
        bool CanFishWith(uint id)
        {
            if (offer(id) is not { } seller || inBags(id) == 0 && ToBuy(id, 1, 0, seller.Affordable) == 0) return false;
            exchangeBaits[id] = seller.Vendor;
            return true;
        }
        return options with
        {
            ScripBait = CanFishWith,
            BuyExchange = (id, amount) => exchangeBaits.TryGetValue(id, out var vendor) ? new(true, vendor) : options.BuyExchange?.Invoke(id, amount),
        };
    }

    public static bool IsExchangeBait(PlanLine line) => line.Supply == Supply.Exchange && line.NeededFor.Count > 0;

    public void FinishRequest() => Pending = 0;
}
