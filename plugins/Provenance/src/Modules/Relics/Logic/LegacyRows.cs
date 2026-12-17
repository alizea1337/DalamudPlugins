using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

/// <summary>Joins the two Talan rows for a gatherer and follows Limbeth's recipe inputs back to Material A.</summary>
internal static class LegacyRows
{
    internal const uint Recovery = 262445, RecoveryTopic = 3276839, Salvager = 1006004;
    internal const uint Materials = 3866630, MaterialA = 1770487, Books = 1770502, Demimateria = 1770484;
    internal const uint Fieldcraft = 8150, Mastercraft = 8155, Moonstone = 10124;
    internal static readonly uint[] ClassQuests = [66075, 65838, 65820, 66194, 65602, 66190, 66186, 65806, 66182, 65549, 66654];

    private static InvalidDataException Bad(RelicShopRow row) =>
        new(L($"Couldn’t verify the tool upgrade in shop {row.Shop}, row {row.Index}."));

    internal static RelicPurchase ScripOffer(RelicShopRow row, uint quest, uint currency, uint expectedItem = 0)
    {
        var (item, price) = (row.Shop, row.Index) switch
        {
            (Demimateria, 19) => (Mastercraft, 800),
            (Demimateria, 20) => (Fieldcraft, 200),
            (Books, >= 40 and <= 47) => (expectedItem, 100),
            (MaterialA, >= 1 and <= 8) => (expectedItem, 25),
            _ => (0u, 0),
        };
        if (item == 0 || row.Item != item || row.Mode != 16 || row.Count != 1 || row.Hq || row.ExtraReward || quest != 0
            || row.Costs is not [var cost] || cost != new RelicCostRow(2, (uint)price, 3))
            throw new InvalidDataException(L($"Couldn’t verify the component exchange in shop {row.Shop}, row {row.Index}."));
        return new(item, row.Shop, currency, price, row.Shop == Books ? 66959u : 67631u) { Row = row.Index };
    }

    internal static bool SealCategory(uint company, int tier) => company is >= 1 and <= 3 && tier == 3;

    internal static RelicPurchase RecoveryOffer(RelicGilRow row, uint job, uint achievement)
    {
        var lucis = row.Index == 22 + job - 8;
        var group = lucis ? job < 16 ? 1078u : 1079u : 0u;
        if (job is < 8 or > 18 || row.Shop != Recovery || !lucis && row.Index != 10 + job - 8
            || row.Hq || row.Price != 1000 || row.Tool.Item == 0 || RelicRows.Job(row.Tool.Category) != job
            || row.Tool.Level != (lucis ? 90 : 55) || achievement != group || row.Quest != ClassQuests[job - 8])
            throw new InvalidDataException(L($"Couldn’t read the gil price in shop {Recovery}, row {row.Index}."));
        return new(row.Tool.Item, Recovery, 1, (int)row.Price, row.Quest) { Row = row.Index, Achievement = group };
    }

    internal static RelicStage Lucis(RelicToolRow tool, RelicShopRow row, uint quest, RelicRecipeRow? recipe = null,
        RelicShopRow? seal = null)
    {
        var job = RelicRows.Job(tool.Category);
        var craft = job < 16;
        var last = tool.Level == 90;
        var shop = craft ? last ? 1769555u : 1769554u : last ? 1769551u : 1769521u;
        if (job == 0 || ClassQuests[job - 8] != quest || tool.Level is not (75 or 90)
            || !row.SingleReward || row.Item != tool.Item || row.Shop != shop || row.Index != job - (craft ? 8 : 16)
            || row.Costs is not [{ Item: > 0, Count: 1, Type: 0, Collectability: 0 } previous, _, _]
            || row.Costs[last ? 2 : 1] != (last ? new RelicCostRow(Moonstone, 5) : new RelicCostRow(Mastercraft, 1)))
            throw Bad(row);
        var payment = row.Costs[last ? 1 : 2];
        if (payment.Item == 0 || payment.Count != (craft && last ? 5 : 1) || payment.Type != (craft && last ? 1 : 0)
            || payment.Collectability != 0) throw Bad(row);
        var components = row.Costs.Skip(1).Select(c => new RelicComponent(c.Item, (int)c.Count, [], c.Type == 1)).ToArray();
        var index = last ? 0 : 1;
        if (craft)
        {
            if (recipe is not { Yield: 1, Tool: 0 } || recipe.CraftType + 8 != job || seal != null
                || !recipe.Ingredients.Any(i => i.ItemId == (last ? 10112 + job - 8 : Fieldcraft) && i.Amount == (last ? 3 : 2)))
                throw Bad(row);
            components[index] = components[index] with
            {
                Recipe = new(recipe.Id, recipe.Expert, recipe.Ingredients, null),
                EitherQuality = !last,
            };
        }
        else
        {
            if (seal is not { SingleReward: true } || seal.Shop != shop || seal.Index != row.Index + 3 || seal.Item != payment.Item
                || seal.Costs is not [{ Item: > 0, Type: 0, Collectability: 0 } raw, var extra]
                || raw.Count != (job == 18 ? last ? 10 : 1 : 30)
                || extra != (last ? new RelicCostRow(10120 + job - 16, 15) : new RelicCostRow(Fieldcraft, 2)))
                throw Bad(row);
            components[index] = components[index] with
            {
                Barter = new(shop, seal.Index, raw.Item, (int)raw.Count, Extra: new(extra.Item, extra.Count)),
            };
        }
        return RelicTrack.Lucis.Stage(job, last ? 2 : 1, previous.Item, tool.Item, tool.Level, components,
            story: [quest, RelicTrack.Lucis.Introduction]) with
        {
            Shop = shop, Row = row.Index, RequiredTool = 0, Book = craft ? job - 7 : 0,
        };
    }

    internal static RelicStage Resplendent(RelicToolRow tool, RelicShopRow row, uint book, IReadOnlyList<RelicComponent> tiers)
    {
        var job = RelicRows.Job(tool.Category);
        if (job is < 8 or > 15 || tool.Level != 500 || !row.SingleReward || row.Item != tool.Item || row.Index != job - 8
            || row.Shop != RelicTrack.Resplendent.Steps[0].Shop || book != job + 64 || tiers.Count != 3
            || row.Costs is not [var cost] || cost != new RelicCostRow(tiers[2].Item, 60)) throw Bad(row);
        for (var i = 0; i < 3; i++)
        {
            var input = i == 0 ? 33186 + job - 8 : tiers[i - 1].Item;
            if (tiers[i].Item != 33194 + job - 8 + 8 * i
                || tiers[i].Sources is not [{ Shop: Materials, RequiredQuest: 0, Recipe: { Expert: true } recipe } source]
                || recipe.Id != 34603 + job - 8 + 8 * i || source.Item != 36311 + job - 8 + 8 * i
                || !recipe.Ingredients.Any(a => a.ItemId == input && a.Amount == (i == 0 ? 1 : 2))
                || source.Rating.Payout(int.MaxValue) != 2) throw Bad(row);
        }
        return RelicTrack.Resplendent.Stage(job, 1, 0, tool.Item, tool.Level, [tiers[2] with { Quantity = 60 }])
            with { Row = row.Index, Book = book, Conversions = tiers };
    }
}
