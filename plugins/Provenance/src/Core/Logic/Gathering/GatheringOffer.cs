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
    // The bags can show the yield a moment after the window shows the end of the swing. Shorter than a swing by hand takes to yield.
    private static readonly TimeSpan Settling = TimeSpan.FromMilliseconds(900);
    private bool Executing { get; init; }
    private DateTime? Resolved { get; init; }
    private bool Over { get; init; }
    public bool Watching => Integrity.HasValue && !Over;

    // A miss consumes an attempt too. Never renew the claim when a later swing starts
    // or if a previously unreadable window reappears with the same number of attempts.
    public GatheringClick Observe(bool executing, int? remaining, DateTime now)
    {
        if (!Watching) return this;
        var anotherSwing = (Resolved != null && executing && !Executing) || (remaining is { } left && left != Integrity && left != Integrity - 1);
        return this with
        {
            Executing = executing,
            Resolved = Resolved ?? (remaining != Integrity || (Executing && !executing) ? now : null),
            Over = anotherSwing || now - Resolved >= Settling,
        };
    }

    // The old swing still gates the next click, but selecting a different item ends its claim on drops.
    public uint OwnedItem(DateTime now, bool ownsNode, uint? followUp)
        => ownsNode && !Over && !(now - Resolved >= Settling) && (Integrity is null or > 0) && now <= Until
            && (followUp == null || followUp == Item) ? Item : 0;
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
