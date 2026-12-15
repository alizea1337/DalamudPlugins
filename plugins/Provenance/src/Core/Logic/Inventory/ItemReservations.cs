using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Inventory;

/// <summary>
/// Items in the bags held for one activity (a levequest's hand-in, a relic's components): no other activity crafts with
/// them, eats or drinks them, reduces, discards, sells or hands them in. Saved per character.
/// </summary>
public sealed class ItemReservation
{
    public uint ItemId { get; set; }
    public bool Hq { get; set; }
    public int Count { get; set; }
    /// <summary>The activity that holds them (its key, "levequests"); only it may use them.</summary>
    public string Owner { get; set; } = "";
    public DateTime Created { get; set; }
}

/// <summary>One character's reservations: reserve, release and how many of an item are held from a caller.</summary>
internal sealed class ItemReservations
{
    private readonly List<ItemReservation> entries;

    /// <param name="entries">The character's saved list; changed in place.</param>
    public ItemReservations(List<ItemReservation> entries) => this.entries = entries;

    public IReadOnlyList<ItemReservation> Entries => entries;
    public bool Empty => entries.Count == 0;

    /// <summary>Holds <paramref name="count"/> more of an item for <paramref name="owner"/> (added to its entry for that item and quality).</summary>
    public void Reserve(string owner, uint itemId, bool hq, int count, DateTime now)
    {
        if (count <= 0 || itemId == 0 || string.IsNullOrEmpty(owner)) return;
        if (Find(owner, itemId, hq) is { } entry) entry.Count += count;
        else entries.Add(new ItemReservation { Owner = owner, ItemId = itemId, Hq = hq, Count = count, Created = now });
    }

    /// <summary>Everything <paramref name="owner"/> holds.</summary>
    public void Release(string owner) => entries.RemoveAll(e => e.Owner == owner);

    /// <summary>Every quality of one item <paramref name="owner"/> holds.</summary>
    public void Release(string owner, uint itemId) => entries.RemoveAll(e => e.Owner == owner && e.ItemId == itemId);

    /// <summary>Up to <paramref name="count"/> of one item and quality (handed in, used by the owner).</summary>
    public void Release(string owner, uint itemId, bool hq, int count)
    {
        if (Find(owner, itemId, hq) is not { } entry || count <= 0) return;
        entry.Count -= count;
        if (entry.Count <= 0) entries.Remove(entry);
    }

    /// <summary>How many of an item in this quality are held from <paramref name="except"/> (null: from everyone).</summary>
    public int Held(uint itemId, bool hq, string? except = null)
        => entries.Where(e => e.ItemId == itemId && e.Hq == hq && e.Owner != except).Sum(e => e.Count);

    /// <summary>How many of an item in either quality are held from <paramref name="except"/>.</summary>
    public int HeldAnyQuality(uint itemId, string? except = null)
        => entries.Where(e => e.ItemId == itemId && e.Owner != except).Sum(e => e.Count);

    /// <summary>The items with anything held from <paramref name="except"/>.</summary>
    public IReadOnlySet<uint> HeldItems(string? except = null)
        => entries.Where(e => e.Owner != except && e.Count > 0).Select(e => e.ItemId).ToHashSet();

    /// <summary>Per item, how many are held from <paramref name="except"/>, both qualities together.</summary>
    public Dictionary<uint, int> HeldCounts(string? except = null)
        => entries.Where(e => e.Owner != except && e.Count > 0).GroupBy(e => e.ItemId).ToDictionary(g => g.Key, g => g.Sum(e => e.Count));

    /// <summary>What a caller may use of <paramref name="have"/> when <paramref name="held"/> are reserved.</summary>
    public static int Free(int have, int held) => Math.Max(0, have - held);

    /// <summary>Spending <paramref name="spend"/> leaves every reserved one in the bags.</summary>
    public static bool CanSpend(int have, int held, int spend) => have - spend >= held;

    /// <summary>
    /// Takes the held copies out of counted stock: <paramref name="all"/> (both qualities) and <paramref name="hq"/> (the HQ
    /// part). Without the HQ part a held copy of either quality comes off the total. Nothing goes below zero.
    /// </summary>
    public void Subtract(IDictionary<uint, int> all, IDictionary<uint, int>? hq, string? except = null)
    {
        foreach (var id in HeldItems(except))
        {
            var total = all.TryGetValue(id, out var t) ? t : 0;
            if (total <= 0) continue;
            var heldNq = Held(id, false, except);
            var heldHq = Held(id, true, except);
            if (hq == null)
            {
                all[id] = Free(total, heldNq + heldHq);
                continue;
            }
            var high = Math.Min(total, hq.TryGetValue(id, out var h) ? h : 0);
            var takenHq = Math.Min(heldHq, high);
            var takenNq = Math.Min(heldNq, total - high);
            all[id] = total - takenHq - takenNq;
            if (hq.ContainsKey(id)) hq[id] = high - takenHq;
        }
    }

    private ItemReservation? Find(string owner, uint itemId, bool hq)
        => entries.FirstOrDefault(e => e.Owner == owner && e.ItemId == itemId && e.Hq == hq);
}
