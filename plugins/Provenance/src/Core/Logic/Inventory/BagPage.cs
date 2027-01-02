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
        // Both flagged as loaded without a single slot: the player has no premium saddlebag, or it isn't there yet.
        var noPremium = !premiumFirst.Loaded && !premiumSecond.Loaded
            || premiumFirst is { Loaded: true, Size: 0 } && premiumSecond is { Loaded: true, Size: 0 };
        if (!first.Loaded && !second.Loaded && noPremium) return 0;
        if (!first.Ready || !second.Ready) return null;
        if (noPremium) return 2;
        return premiumFirst.Ready && premiumSecond.Ready ? 4 : null;
    }

    /// <summary>The minimum page count for this order, or null outside a run.</summary>
    public static int? RequiredPages(bool? included, bool? premium) => included switch
    {
        null => null,
        false => 0,
        true => premium == true ? 4 : 2,
    };

    /// <summary>
    /// The saddlebag is what holds the stock up: the bags are readable, but its pages went away or stay half loaded. Waiting may never
    /// bring them back; opening the saddlebag does.
    /// </summary>
    /// <param name="counted">The plan counts the saddlebag.</param>
    /// <param name="required">What a run under way has to see (<see cref="RequiredPages"/>).</param>
    public static bool MissesSaddlebag(bool bagsReady, bool counted, int? required, int? loaded)
        => bagsReady && (loaded == null ? counted || required.HasValue : loaded < required);

    /// <summary>The prefix already counted by this order. Earlier saves only recorded whether the bag was counted.</summary>
    public static int? ForRun(int? loaded, bool? included, bool? premium)
    {
        var required = RequiredPages(included, premium);
        if (required == null) return loaded;
        if (required == 0) return 0;
        if (loaded is not (2 or 4) || loaded < required) return null;
        return premium == null ? loaded : required;
    }

    /// <summary>Compare equal page sets or extend the baseline first. When a pair is
    /// missing or incomplete, neither operation is safe.</summary>
    public static (int? Comparable, int? AdditionalFrom) Compare(int? loaded, bool? included, bool? premium)
    {
        if (loaded is not (0 or 2 or 4)) return default;
        var counted = ForRun(loaded, included, premium);
        return counted == loaded ? (loaded, null) : (null, counted);
    }

    /// <summary>
    /// The saddlebag is as it was when a purchase began. One not opened since the login counts as well: nothing can come out of it
    /// without its pages loading, which changes the count.
    /// </summary>
    public static bool KnownStorage(int? loaded, int expected) => expected is 0 or 2 or 4 && loaded == expected;
}

/// <summary>What was already on the additional pages when the game first made them readable.
/// Add only this part to the starting stock, so a transfer is neutral and earlier gains survive.</summary>
internal sealed record SaddlebagAddition(int TotalPages, Dictionary<uint, int> All, Dictionary<uint, int> Hq)
{
    public bool IncludesPremium => TotalPages == 4;

    public Dictionary<uint, int> Include(IReadOnlyDictionary<uint, int> start, bool high, bool targetsOnly = false)
    {
        var counts = new Dictionary<uint, int>(start);
        foreach (var (item, count) in high ? Hq : All)
            if (!targetsOnly || start.ContainsKey(item))
                counts[item] = counts.GetValueOrDefault(item) + count;
        return counts;
    }
}
