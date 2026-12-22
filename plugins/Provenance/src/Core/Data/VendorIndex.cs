using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Data;

/// <summary>One way to buy an item for gil: which NPC, which of its shops, where it stands.</summary>
/// <param name="MenuLabels">Menu entries that lead to the shop when talking to the NPC (outermost first).</param>
internal sealed record VendorOffer(uint NpcId, string NpcName, uint ShopId, uint TerritoryId, Vector2 Position, uint Price, IReadOnlyList<string> MenuLabels)
{
    /// <summary>The quests and the achievement the game asks for before this NPC sells it.</summary>
    public ShopGate Gate { get; init; } = ShopGate.None;
    public string PlaceName => Services.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(TerritoryId)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
}

/// <summary>
/// Gil vendors with a known position. Positions come from the shipped vendors.json (built by
/// tools/VendorTable from Teamcraft's NPC data); which shop sells what comes from the game data.
/// Only cities and open zones are used, never housing districts.
/// </summary>
internal sealed class VendorIndex
{
    private const string Resource = "Provenance.Resources.vendors.json";
    private readonly Dictionary<uint, List<VendorOffer>> offers = new();
    private readonly Dictionary<(uint Npc, uint Shop), VendorOffer> shops = new();

    /// <summary>The vendors that sell an item to this character: closed shops are left out (<see cref="ShopAccess"/>). Framework thread.</summary>
    public IReadOnlyList<VendorOffer> For(uint itemId)
    {
        var all = All(itemId);
        return all.All(o => ShopAccess.Lock(o.Gate) == null) ? all : all.Where(o => ShopAccess.Lock(o.Gate) == null).ToList();
    }

    /// <summary>Every vendor of an item, whoever it is open to.</summary>
    public IReadOnlyList<VendorOffer> All(uint itemId) => offers.TryGetValue(itemId, out var l) ? l : Array.Empty<VendorOffer>();
    public IEnumerable<uint> Items => offers.Keys;
    /// <summary>One location and menu path per ordinary gil shop open to this character, including shops that only buy the player's item. Framework thread.</summary>
    public IEnumerable<VendorOffer> Shops => shops.Values.Where(s => ShopAccess.Lock(s.Gate) == null);

    public static VendorIndex Build()
    {
        var index = new VendorIndex();
        var positions = LoadPositions();
        var territories = Services.Data.GetExcelSheet<TerritoryType>();
        var npcs = Services.Data.GetExcelSheet<ENpcBase>();
        var names = Services.Data.GetExcelSheet<ENpcResident>();
        var items = Services.Data.GetExcelSheet<Item>();
        var shops = Services.Data.GetSubrowExcelSheet<GilShopItem>();
        var gilShops = Services.Data.GetExcelSheet<GilShop>();
        var topics = Services.Data.GetExcelSheet<TopicSelect>();
        var pre = Services.Data.GetExcelSheet<PreHandler>();

        foreach (var (npcId, (territory, position)) in positions)
        {
            // Cities (0) and open zones (1) only; housing districts and instances are left out.
            if (territories.GetRowOrDefault(territory) is not { } t || t.TerritoryIntendedUse.RowId is not (0 or 1)) continue;
            if (npcs.GetRowOrDefault(npcId) is not { } npc) continue;
            var npcName = names.GetRowOrDefault(npcId)?.Singular.ExtractText() ?? "";

            foreach (var data in npc.ENpcData)
                Collect(data.RowId, new List<string>(), 0, ShopGate.None.And(ShopAccess.KnownQuest(NpcGates.StandsAfter(npcId))));

            void Collect(uint id, List<string> labels, int depth, ShopGate gate)
            {
                if (id == 0 || depth > 2) return;
                if (shops.HasRow(id))
                {
                    var shop = gilShops.GetRowOrDefault(id);
                    var shopName = shop?.Name.ExtractText() ?? "";
                    gate = gate.And(ShopAccess.KnownQuest(shop?.Quest.RowId ?? 0));
                    var path = shopName.Length > 0 ? labels.Append(shopName).ToList() : labels;
                    foreach (var entry in shops.GetRow(id))
                    {
                        var item = entry.Item.RowId;
                        if (item == 0) continue;
                        var price = items.GetRowOrDefault(item)?.PriceMid ?? 0;
                        if (!index.offers.TryGetValue(item, out var list)) index.offers[item] = list = new List<VendorOffer>();
                        if (list.Any(o => o.NpcId == npcId && o.ShopId == id)) continue;
                        // Which of the two quests a few items name counts isn't known: closed only while neither is done.
                        var quests = entry.QuestRequired.Where(q => q.RowId != 0).Select(q => ShopAccess.KnownQuest(q.RowId)).ToList();
                        var offer = new VendorOffer(npcId, npcName, id, territory, position, price, path) { Gate = gate };
                        var own = gate.And(quests.Count == 1 ? quests[0] : 0, entry.AchievementRequired.RowId);
                        list.Add(offer with { Gate = quests.Count > 1 && !quests.Contains(0) ? own.AndAny(quests) : own });
                        // The shop itself doesn't ask for what one of its items does.
                        index.shops.TryAdd((npcId, id), offer);
                    }
                    return;
                }
                if (topics.GetRowOrDefault(id) is { } topic)
                {
                    var name = topic.Name.ExtractText();
                    foreach (var s in topic.Shop) Collect(s.RowId, name.Length > 0 ? labels.Append(name).ToList() : labels, depth + 1, gate);
                    return;
                }
                if (pre.GetRowOrDefault(id) is { } p) Collect(p.Target.RowId, labels, depth + 1, gate.And(ShopAccess.KnownQuest(p.UnlockQuest.RowId)));
            }
        }
        return index;
    }

    /// <summary>NPC id → zone and world X/Z, from the shipped vendors.json (gil vendors and exchanges).</summary>
    internal static Dictionary<uint, (uint Territory, Vector2 Position)> LoadPositions()
    {
        var result = new Dictionary<uint, (uint, Vector2)>();
        // A table that can't be read (a rebuild gone wrong) turns vendor buying off, never the whole catalogue.
        try { ReadPositions(result); }
        catch (Exception e) { Services.Log.Error(e, "vendors.json couldn't be read; vendor buying knows only what it read before the error"); }
        return result;
    }

    private static void ReadPositions(Dictionary<uint, (uint, Vector2)> result)
    {
        using var stream = typeof(VendorIndex).Assembly.GetManifestResourceStream(Resource);
        if (stream == null)
        {
            Services.Log.Warning("vendors.json is missing from the plugin; vendor buying is off");
            return;
        }
        using var doc = JsonDocument.Parse(stream);
        foreach (var npc in doc.RootElement.GetProperty("vendors").EnumerateObject())
        {
            if (!uint.TryParse(npc.Name, out var id)) continue;
            var v = npc.Value;
            result[id] = ((uint)v[0].GetSingle(), new Vector2(v[1].GetSingle(), v[2].GetSingle()));
        }
    }
}
