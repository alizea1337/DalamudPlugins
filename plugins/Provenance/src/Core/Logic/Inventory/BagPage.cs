using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Inventory;

/// <summary>One inventory page. The loaded flag can precede the backing storage.</summary>
internal readonly record struct BagPage(bool Loaded, bool Storage, int Size)
{
    public const int Slots = 35;
    public bool HasSlots(int expected) => Loaded && Storage && Size == expected;
    public bool Ready => HasSlots(Slots);

    public bool Complete(Func<int, bool> readable)
    {
        if (!Ready) return false;
        for (var slot = 0; slot < Slots; slot++)
            if (!readable(slot)) return false;
        return true;
    }

    /// <summary>Zero before the saddlebag is loaded. Null during a partial load or transfer.
    /// The two extra pages are optional, but never count half a pair.</summary>
    public static int? SaddlebagPages(BagPage first, BagPage second, BagPage premiumFirst, BagPage premiumSecond)
    {
        if (!first.Loaded && !second.Loaded && !premiumFirst.Loaded && !premiumSecond.Loaded) return 0;
        if (!first.Ready || !second.Ready) return null;
        if (!premiumFirst.Loaded && !premiumSecond.Loaded) return 2;
        return premiumFirst.Ready && premiumSecond.Ready ? 4 : null;
    }

    /// <summary>The prefix already counted by this order. Earlier saves only recorded whether the bag was counted.</summary>
    public static int? ForRun(int? loaded, bool? included, bool? premium)
    {
        if (included == false) return 0;
        if (included == null) return loaded;
        if (loaded is not (2 or 4) || premium == true && loaded != 4) return null;
        return premium == false ? 2 : loaded;
    }
}

/// <summary>What was already on the additional pages when the game first made them readable.
/// Add only this part to the starting stock, so a transfer is neutral and earlier gains survive.</summary>
internal sealed record SaddlebagAddition(int Pages, Dictionary<uint, int> All, Dictionary<uint, int> Hq)
{
    public Dictionary<uint, int> Include(IReadOnlyDictionary<uint, int> start, bool high, bool targetsOnly = false)
    {
        var counts = new Dictionary<uint, int>(start);
        foreach (var (item, count) in high ? Hq : All)
            if (!targetsOnly || start.ContainsKey(item))
                counts[item] = counts.GetValueOrDefault(item) + count;
        return counts;
    }
}
