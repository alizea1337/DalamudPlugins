using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace Provenance.Core.Data;

/// <summary>What one retainer held the last time its inventory was open.</summary>
[Serializable]
public sealed class RetainerStock
{
    public string Name { get; set; } = "";
    public DateTime SeenUtc { get; set; }
    public Dictionary<uint, int> Items { get; set; } = new();
    /// <summary>What the game's list last said, and whether the items count (<see cref="Logic.Run.RetainerUse"/>).</summary>
    public bool Listed { get; set; } = true;
    public bool Usable { get; set; } = true;
    internal Logic.Run.RetainerUse Use { get => new(Listed, Usable); set => (Listed, Usable) = (value.Listed, value.Usable); }
}

/// <summary>
/// Remembers retainer inventories. The game only loads a retainer's bags while that retainer is
/// open at a summoning bell, so Provenance notes them whenever that happens (yours or a run's).
/// </summary>
internal static unsafe class RetainerCache
{
    private static readonly InventoryType[] Pages =
    {
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7, InventoryType.RetainerCrystals,
    };

    private static readonly Logic.Run.RetainerSampling Sampling = new();

    /// <summary>A retainer's inventory was just read (framework thread), before it is saved: a run notes what it saw.</summary>
    public static event Action<ulong, IReadOnlyDictionary<uint, int>>? Captured;

    /// <summary>Framework thread; snapshots the open retainer about once a second.</summary>
    public static void Tick(Configuration config) => Capture(config);

    // Before closing a withdrawal window the live contents supersede the usual polling interval.
    public static bool Capture(Configuration config, ulong? expectedRetainer = null)
    {
        if (!Services.PlayerState.IsLoaded || !Sampling.Due(DateTime.UtcNow, expectedRetainer.HasValue)) return false;
        var inv = Game.BagReader.Manager;
        if (inv == null) return false;
        var rm = RetainerManager.Instance();
        var retainer = rm == null ? null : rm->GetActiveRetainer();
        if (retainer == null || retainer->RetainerId == 0 || expectedRetainer.HasValue && expectedRetainer != retainer->RetainerId) return false;
        var items = new Dictionary<uint, int>();
        var slots = 0;
        foreach (var type in Pages)
        {
            var c = inv->GetInventoryContainer(type);
            if (!Game.BagReader.Ready(c, type)) return false;
            if (type != InventoryType.RetainerCrystals) slots += c->Size;
            for (var i = 0; i < c->Size; i++)
            {
                var slot = Game.BagReader.Slot(c, type, i);
                if (slot == null) return false;
                if (slot->ItemId == 0 || slot->Quantity == 0) continue;
                items[slot->ItemId] = items.GetValueOrDefault(slot->ItemId) + slot->Quantity;
            }
        }
        // A short page must not replace the previous complete record with apparent losses.
        if (slots < 175) return false;

        NotOpened.Remove(retainer->RetainerId);
        Captured?.Invoke(retainer->RetainerId, items);
        var mine = For(config, Services.PlayerState.ContentId, create: true)!;
        var stock = new RetainerStock { Name = retainer->NameString, SeenUtc = DateTime.UtcNow, Items = items };
        if (mine.TryGetValue(retainer->RetainerId, out var old) && old.Use == Logic.Run.RetainerUse.Opened && SameItems(old.Items, items)) { old.SeenUtc = stock.SeenUtc; return true; }
        mine[retainer->RetainerId] = stock;
        config.Save();
        return true;
    }

    private static string listSeen = "";
    private static DateTime nextList;

    /// <summary>
    /// Framework thread, between runs (a retainer leaving the count during one would look like items lost): which remembered retainers
    /// can be called. <c>Available</c> is undocumented, so it is believed only while the list calls at least one retainer available.
    /// </summary>
    public static void ReadList(Configuration config)
    {
        if (DateTime.UtcNow < nextList || !Services.PlayerState.IsLoaded || For(config, Services.PlayerState.ContentId) is not { Count: > 0 } mine) return;
        nextList = DateTime.UtcNow.AddSeconds(1);
        foreach (var id in NotOpened)
            if (mine.TryGetValue(id, out var stock)) stock.Use = stock.Use.DidNotOpen();
        if (NotOpened.Count > 0) config.Save();
        NotOpened.Clear();
        var rm = RetainerManager.Instance();
        if (rm == null || !rm->IsReady) return;
        var listed = new Dictionary<ulong, bool>();
        foreach (ref var r in rm->Retainers)
            if (r.RetainerId != 0) listed[r.RetainerId] = r.Available;
        if (!listed.ContainsValue(true)) return;
        var changed = false;
        foreach (var (id, stock) in mine)
        {
            if (!listed.TryGetValue(id, out var available)) continue;
            var use = stock.Use.Read(available);
            changed |= use != stock.Use;
            stock.Use = use;
        }
        // No names: how many the game lists, and how many of the remembered ones count.
        var seen = $"{listed.Count} listed, {listed.Values.Count(a => a)} available; {mine.Count} remembered, {mine.Values.Count(r => r.Usable)} counted";
        if (seen != listSeen) Game.DebugLog.Write("retainers", seen);
        listSeen = seen;
        if (changed) config.Save();
    }

    private static readonly HashSet<ulong> NotOpened = [];

    /// <summary>A retainer was called at the bell and didn't come: once the run is over its items don't count until it is opened.</summary>
    public static void DidNotOpen(ulong retainer) => NotOpened.Add(retainer);
    public static bool WouldNotOpen(ulong retainer) => NotOpened.Contains(retainer);

    /// <summary>The remembered retainers whose items count.</summary>
    /// <param name="known">Retainers that count whatever became of them since: a run's gains are measured against what they held at its start.</param>
    public static Dictionary<ulong, RetainerStock>? Counted(Configuration config, ulong contentId, IReadOnlyCollection<ulong>? known = null)
        => For(config, contentId)?.Where(r => r.Value.Usable || known?.Contains(r.Key) == true).ToDictionary(r => r.Key, r => r.Value);

    public static Dictionary<ulong, RetainerStock>? For(Configuration config, ulong contentId, bool create = false)
    {
        if (config.Retainers.TryGetValue(contentId, out var d)) return d;
        if (!create) return null;
        return config.Retainers[contentId] = new Dictionary<ulong, RetainerStock>();
    }

    /// <summary>
    /// Total of an item across the current character's remembered retainers, without those that couldn't be called during this run: a plan
    /// gets what they hold some other way. With <paramref name="skippedToo"/> they stay in (a run's gains: nothing was lost).
    /// </summary>
    public static Dictionary<uint, int> Totals(Configuration config, IReadOnlyCollection<ulong>? known = null, bool skippedToo = false)
    {
        var totals = new Dictionary<uint, int>();
        if (!Services.PlayerState.IsLoaded || Counted(config, Services.PlayerState.ContentId, known) is not { } mine) return totals;
        foreach (var (retainer, r) in mine)
        foreach (var (id, n) in r.Items)
            if (skippedToo || !WouldNotOpen(retainer))
            totals[id] = totals.GetValueOrDefault(id) + n;
        return totals;
    }

    /// <summary>Each remembered retainer's items, by retainer ID. Capture replaces a retainer's item table, never edits it.</summary>
    public static Dictionary<ulong, IReadOnlyDictionary<uint, int>> ByRetainer(Configuration config, IReadOnlyCollection<ulong>? known = null)
    {
        var all = new Dictionary<ulong, IReadOnlyDictionary<uint, int>>();
        if (!Services.PlayerState.IsLoaded || Counted(config, Services.PlayerState.ContentId, known) is not { } mine) return all;
        foreach (var (id, r) in mine) all[id] = r.Items;
        return all;
    }

    private static bool SameItems(Dictionary<uint, int> a, Dictionary<uint, int> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in a) if (!b.TryGetValue(k, out var w) || w != v) return false;
        return true;
    }
}
