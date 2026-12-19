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
    /// <summary>Collectables (a relic's components): held from reduction, appraisal and deliveries, not from ordinary use.</summary>
    public bool Collectable { get; set; }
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

    /// <summary>The activities holding anything, in the order they first reserved.</summary>
    public IReadOnlyList<string> Owners() => entries.Select(e => e.Owner).Distinct().ToList();

    /// <summary>Holds <paramref name="count"/> more of an item for <paramref name="owner"/> (added to its entry for that item and kind).</summary>
    /// <remarks>
    /// Only items already in the bags, in the exact quality the owner will use (a normal-quality reservation is never met
    /// by HQ copies, nor the other way round): a reservation never holds more than the bags hold of that quality, so
    /// anything else shrinks away at the next <see cref="Reconcile"/> (within two seconds while nothing runs).
    /// </remarks>
    public void Reserve(string owner, uint itemId, bool hq, int count, DateTime now, bool collectable = false)
    {
        if (count <= 0 || itemId == 0 || string.IsNullOrEmpty(owner)) return;
        if (Find(owner, itemId, hq, collectable) is { } entry) entry.Count += count;
        else entries.Add(new ItemReservation { Owner = owner, ItemId = itemId, Hq = hq, Collectable = collectable, Count = count, Created = now });
    }

    /// <summary>Everything <paramref name="owner"/> holds.</summary>
    public void Release(string owner) => entries.RemoveAll(e => e.Owner == owner);

    /// <summary>Every kind of one item <paramref name="owner"/> holds.</summary>
    public void Release(string owner, uint itemId) => entries.RemoveAll(e => e.Owner == owner && e.ItemId == itemId);

    /// <summary>Up to <paramref name="count"/> of one item and kind (handed in, used by the owner).</summary>
    public void Release(string owner, uint itemId, bool hq, int count, bool collectable = false)
    {
        if (Find(owner, itemId, hq, collectable) is not { } entry || count <= 0) return;
        entry.Count -= count;
        if (entry.Count <= 0) entries.Remove(entry);
    }

    /// <summary>The entries <paramref name="release"/> picks (an owner that is gone or done with them). Returns how many went.</summary>
    public int ReleaseWhere(Func<ItemReservation, bool> release) => entries.RemoveAll(e => release(e));

    /// <summary>
    /// Shrinks every reservation to what the bags still hold (sold, stored, used by the owner), the newest entries first.
    /// True when anything changed.
    /// </summary>
    /// <param name="bagCount">Copies of an item in a quality in the bags.</param>
    /// <param name="collectables">Collectable copies of an item in the bags.</param>
    /// <param name="pouch">Copies of an item in the Cosmopouch (counted with the normal-quality ones).</param>
    /// <remarks>
    /// Exact quality: a normal-quality reservation is met only by normal-quality copies (bags and Cosmopouch), a
    /// high-quality one only by HQ copies; collectables are counted per item, whatever their quality flag.
    /// </remarks>
    public bool Reconcile(Func<uint, bool, int> bagCount, Func<uint, int> collectables, Func<uint, int>? pouch = null)
    {
        var changed = false;
        foreach (var group in entries.GroupBy(e => (e.ItemId, Hq: !e.Collectable && e.Hq, e.Collectable)).ToList())
        {
            var (id, hq, collectable) = group.Key;
            var have = collectable ? collectables(id)
                : hq ? bagCount(id, true)
                : bagCount(id, false) + (pouch?.Invoke(id) ?? 0);
            var over = group.Sum(e => e.Count) - Math.Max(0, have);
            foreach (var entry in group.OrderByDescending(e => e.Created).ThenByDescending(entries.IndexOf))
            {
                if (over <= 0) break;
                var cut = Math.Min(over, entry.Count);
                entry.Count -= cut;
                over -= cut;
                changed = true;
            }
        }
        if (changed) entries.RemoveAll(e => e.Count <= 0);
        return changed;
    }

    /// <summary>How many ordinary copies of an item in this quality are held from <paramref name="except"/> (null: from everyone).</summary>
    public int Held(uint itemId, bool hq, string? except = null)
        => Ordinary(except).Where(e => e.ItemId == itemId && e.Hq == hq).Sum(e => e.Count);

    /// <summary>How many ordinary copies of an item in either quality are held from <paramref name="except"/>.</summary>
    public int HeldAnyQuality(uint itemId, string? except = null)
        => Ordinary(except).Where(e => e.ItemId == itemId).Sum(e => e.Count);

    /// <summary>How many collectables of an item are held from <paramref name="except"/>.</summary>
    public int HeldCollectables(uint itemId, string? except = null)
        => entries.Where(e => e.Collectable && e.Owner != except && e.ItemId == itemId).Sum(e => e.Count);

    /// <summary>The items with ordinary copies held from <paramref name="except"/>.</summary>
    public IReadOnlySet<uint> HeldItems(string? except = null) => Ordinary(except).Select(e => e.ItemId).ToHashSet();

    /// <summary>The items with collectables held from <paramref name="except"/>.</summary>
    public IReadOnlySet<uint> HeldCollectableItems(string? except = null)
        => entries.Where(e => e.Collectable && e.Owner != except && e.Count > 0).Select(e => e.ItemId).ToHashSet();

    /// <summary>
    /// Per item, how many ordinary copies are held from <paramref name="except"/>, both qualities together. Given the bags'
    /// counts (<paramref name="bags"/> both qualities, <paramref name="hq"/> the HQ part), each quality is held only from
    /// the copies of that quality there.
    /// </summary>
    public Dictionary<uint, int> HeldCounts(IReadOnlyDictionary<uint, int>? bags = null, IReadOnlyDictionary<uint, int>? hq = null, string? except = null)
    {
        var held = new Dictionary<uint, int>();
        foreach (var id in HeldItems(except))
        {
            var nq = Held(id, false, except);
            var high = Held(id, true, except);
            if (bags != null)
            {
                var total = bags.TryGetValue(id, out var t) ? t : 0;
                var bagHq = Math.Min(total, hq != null && hq.TryGetValue(id, out var h) ? h : 0);
                nq = Math.Min(nq, total - bagHq);
                high = Math.Min(high, bagHq);
            }
            if (nq + high > 0) held[id] = nq + high;
        }
        return held;
    }

    /// <summary>What a caller may use of <paramref name="have"/> when <paramref name="held"/> are reserved.</summary>
    public static int Free(int have, int held) => Math.Max(0, have - held);

    /// <summary>Spending <paramref name="spend"/> leaves every reserved one in the bags.</summary>
    public static bool CanSpend(int have, int held, int spend) => have - spend >= held;

    /// <summary>Of <paramref name="eligible"/> copies a caller would take (of <paramref name="have"/> in all), how many may go while <paramref name="held"/> stay.</summary>
    public static int Spendable(int eligible, int have, int held) => Math.Min(eligible, Free(have, held));

    /// <summary>
    /// As <see cref="Spendable(int, int, int)"/>, with <paramref name="kept"/> more copies left for the player. They are
    /// taken as eligible (the caller can't choose which copy goes), so only eligible copies beyond them may go.
    /// </summary>
    public static int Spendable(int eligible, int have, int held, int kept)
        => Spendable(Math.Max(0, eligible - kept), Math.Max(0, have - kept), held);

    /// <summary>
    /// Takes the held ordinary copies out of counted stock: <paramref name="all"/> (both qualities) and <paramref name="hq"/>
    /// (the HQ part). Without the HQ part a held copy of either quality comes off the total. Nothing goes below zero.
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

    private IEnumerable<ItemReservation> Ordinary(string? except) => entries.Where(e => !e.Collectable && e.Owner != except && e.Count > 0);

    private ItemReservation? Find(string owner, uint itemId, bool hq, bool collectable)
        => entries.FirstOrDefault(e => e.Owner == owner && e.ItemId == itemId && e.Hq == hq && e.Collectable == collectable);
}
