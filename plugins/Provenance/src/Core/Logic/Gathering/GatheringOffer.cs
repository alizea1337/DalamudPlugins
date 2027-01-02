using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Gathering;

/// <summary>One item slot of the gathering window.</summary>
internal sealed record GatherSlot(int Index, uint ItemId, int Yield, int BoonChance, bool Bonus, bool GivingLand, bool Collectable, bool Hidden, bool Rare)
{
    public bool Ordinary => ItemId != 0 && Yield > 0 && !Collectable && !Hidden && !Rare;
}

internal readonly record struct GatheringClick(uint Item, DateTime Until, int? Integrity = null)
{
    private bool Executing { get; init; }
    private bool Resolved { get; init; }
    public bool Watching => Integrity.HasValue && !Resolved;

    // A miss consumes an attempt too. Never renew the claim when a later swing starts
    // or if a previously unreadable window reappears with the same number of attempts.
    public GatheringClick Observe(bool executing, int? remaining) => !Watching ? this : this with
    {
        Executing = executing,
        Resolved = remaining != Integrity || (Executing && !executing),
    };

    // The old swing still gates the next click, but selecting a different item ends its claim on drops.
    public uint OwnedItem(DateTime now, bool ownsNode, uint? followUp)
        => ownsNode && !Resolved && (Integrity is null or > 0) && now <= Until && (followUp == null || followUp == Item) ? Item : 0;
}

/// <summary>Other discoveries seen at the last swing. Keep item IDs only, never a window or slot index.</summary>
internal sealed record GatheringOffer(uint Point, int Integrity, IReadOnlyList<uint> Items)
{
    public static GatheringOffer? After(uint point, int integrity, GatherSlot taken, IReadOnlyList<GatherSlot> slots)
    {
        if (point == 0 || integrity <= 1 || !taken.Ordinary) return null;
        var items = slots.Where(s => s.ItemId != taken.ItemId && s.Ordinary && slots.Count(t => t.ItemId == s.ItemId) == 1)
            .Select(s => s.ItemId).ToArray();
        return items.Length == 0 ? null : new(point, integrity, items);
    }

    public (bool Wait, GatherSlot? Slot) Next(uint item, uint lastClick, bool recentClick, int remaining, IReadOnlyList<GatherSlot> slots)
    {
        if (!recentClick || !Items.Contains(item)) return default;
        if (lastClick == item || remaining == Integrity) return (true, null);
        if (remaining <= 0 || remaining != Integrity - 1 || slots.Count(s => s.ItemId == item) != 1) return default;
        return (false, slots.FirstOrDefault(s => s.ItemId == item && s.Ordinary));
    }
}
