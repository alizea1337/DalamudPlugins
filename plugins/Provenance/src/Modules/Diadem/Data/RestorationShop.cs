using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace Provenance.Modules.Diadem.Data;

internal sealed record RestorationWare(string Name, uint Icon, ExchangeOffer Offer);

/// <summary>Enie's three Skybuilders' Scrip pages, with their localised CustomTalk menu entries.</summary>
internal sealed class RestorationShop
{
    public const uint Scrip = 28063;
    public const uint Firmament = 886;
    public const uint Enie = 1031691;
    public IReadOnlyList<RestorationWare> Wares { get; }

    private RestorationShop(IReadOnlyList<RestorationWare> wares) => Wares = wares;

    public static RestorationShop Read(GameCatalog catalog)
    {
        var stock = new List<RestorationWare>();
        var pages = Services.Data.GetExcelSheet<SpecialShop>();
        var talk = Services.Data.Excel.GetSheet<RawRow>(Dalamud.Utility.ClientLanguageExtensions.ToLumina(Services.Data.Language),
            "custom/006/CtsHwdCurrencyShop_00650");
        var npc = Services.Data.GetExcelSheet<ENpcResident>().GetRowOrDefault(Enie)?.Singular.ExtractText() ?? "Enie";
        var scrip = Services.Data.GetExcelSheet<Item>().GetRowOrDefault(Scrip)?.Name.ExtractText() ?? "Skybuilders’ Scrip";
        // CustomTalk 721546 and the Firmament's final planevent layer.
        foreach (var (shopId, textRow) in new (uint, uint)[] { (1770041, 9), (1770281, 10), (1770301, 11) })
        {
            var label = talk?.GetRowOrDefault(textRow)?.ReadStringColumn(1).ExtractText().Trim();
            if (string.IsNullOrEmpty(label) || pages.GetRowOrDefault(shopId) is not { } page) continue;
            foreach (var listing in page.Item)
            {
                var costs = listing.ItemCosts.Where(c => c.ItemCost.RowId != 0 && c.CurrencyCost > 0).ToArray();
                var goods = listing.ReceiveItems.Where(g => g.Item.RowId != 0 && g.ReceiveCount > 0).ToArray();
                if (costs.Length != 1 || costs[0].ItemCost.RowId != Scrip || goods.Length != 1) continue;
                var item = goods[0].Item.Value;
                var offer = new ExchangeOffer(item.RowId, Enie, npc, Firmament, new Vector2(37.71037f, 140.1359f),
                    Scrip, scrip, (int)costs[0].CurrencyCost, shopId, 0, 0, 0, [label], Units: goods[0].ReceiveCount)
                {
                    ExactMenu = true,
                    DestinationOpen = () => Services.ClientState.TerritoryType == Firmament ||
                        (QuestManager.IsQuestComplete(69208) && Teleporter.CanReach(418)), // Towards the Firmament, via Foundation
                };
                stock.Add(new(item.Name.ExtractText(), item.Icon, offer));
                catalog.AddExchange(offer, Place.Diadem);
            }
        }
        return new(stock.OrderBy(w => w.Name).ToArray());
    }
}
