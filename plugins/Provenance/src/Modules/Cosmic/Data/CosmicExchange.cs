using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Core.Logic.Catalog;
using Provenance.Modules.Cosmic.Logic;
using Provenance.Modules.Cosmic.Run;

namespace Provenance.Modules.Cosmic.Data;

internal static class CosmicExchange
{
    internal static CosmicData Read(GameCatalog catalog)
    {
        var data = CosmicData.Build();
        foreach (var item in data.Shop)
        foreach (var planet in Planets.All)
        {
            if (item.Planet is { } exclusive && exclusive != planet) continue;
            if (Offer(item, planet, catalog) is { } offer) catalog.AddExchange(offer, Place.CosmicExploration);
        }
        return data;
    }

    internal static ExchangeOffer? Offer(CosmicShopItem item, Planet planet, GameCatalog catalog, uint? currentTrader = null)
    {
        if (item.Planet is { } exclusive && exclusive != planet || item.Count <= 0 || item.Cost <= 0) return null;
        var npc = item.Dronebits ? CosmicData.DroneTrader(planet) : CosmicData.Trader(planet);
        if (npc == null) return null;
        var id = !item.Dronebits && currentTrader.HasValue ? currentTrader.Value : npc.Id;
        var name = Services.Data.GetExcelSheet<ENpcResident>().GetRowOrDefault(id)?.Singular.ExtractText();
        var label = Services.Data.GetExcelSheet<SpecialShop>().GetRowOrDefault(item.ShopId)?.Name.ExtractText().Trim();
        if (string.IsNullOrWhiteSpace(name)) return null;
        var menus = new List<string>();
        if (!string.IsNullOrWhiteSpace(label)) menus.Add(label);
        if (item.Dronebits)
        {
            var talk = Services.Data.Excel.GetSheet<RawRow>(Dalamud.Utility.ClientLanguageExtensions.ToLumina(Services.Data.Language), "custom/009/CtsWksTreasure_00966");
            var option = talk?.GetRowOrDefault(10)?.ReadStringColumn(1).ExtractText().Trim();
            if (!string.IsNullOrWhiteSpace(option)) { menus.Add(option); menus.Add(option.TrimEnd('.')); }
        }
        if (menus.Count == 0) return null;
        return new ExchangeOffer(item.ItemId, id, name, npc.Territory, new Vector2(npc.Position.X, npc.Position.Z),
            item.Currency, catalog.ItemNamePlural(item.Currency), item.Cost, item.ShopId, 0, 0, 0, menus.Distinct().ToArray(), Units: (uint)item.Count)
        {
            DestinationOpen = () => Game.Cosmic.CurrentPlanet == planet || Game.Cosmic.Unlocked(planet),
            StartTrip = () => { var trip = new PlanetTrip(); trip.Begin(planet); return trip; },
            ExactMenu = true,
        };
    }
}
