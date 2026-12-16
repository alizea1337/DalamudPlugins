using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Core.Logic.Catalog;
using Provenance.Modules.Diadem.Logic;

namespace Provenance.Modules.Diadem.Data;

/// <summary>Potkin currently stamps Grade 4 deliveries within the crafter's own level bracket.</summary>
internal sealed class RestorationSupplies
{
    private RestorationSupplies(IReadOnlyList<RestorationSupply> rows) => Rows = rows;
    public IReadOnlyList<RestorationSupply> Rows { get; }
    public IReadOnlyDictionary<uint, SkywardTiers> Tiers { get; } = ReadTiers();
    public static bool Eligible(RestorationSupply row, int jobLevel) => row.Eligible(jobLevel);

    public static RestorationSupplies Read(GameCatalog catalog)
    {
        var supplies = new List<RestorationSupply>();
        foreach (var row in Services.Data.GetExcelSheet<HWDCrafterSupply>())
        {
            if (row.RowId is < 1 or > 8) continue;
            uint job = row.RowId + 7;
            foreach (var p in row.HWDCrafterSupplyParams)
            {
                if (p.TermName.RowId != 4 || p.ItemTradeIn.RowId == 0) continue;
                foreach (var recipe in catalog.RecipesFor(p.ItemTradeIn.RowId).Where(r => r.Job.ClassJobId() == job))
                    supplies.Add(new(recipe.RecipeId, recipe.ItemId, catalog.ItemName(recipe.ItemId), job, p.Level, p.LevelMax,
                        p.BaseCollectableRating, p.MidCollectableRating, p.HighCollectableRating,
                        p.BaseCollectableReward.Value.ScriptRewardAmount, p.MidCollectableReward.Value.ScriptRewardAmount,
                        p.HighCollectableReward.Value.ScriptRewardAmount)
                    {
                        BasePoints = p.BaseCollectableRewardPostPhase.ValueNullable?.Points ?? 0,
                        MidPoints = p.MidCollectableRewardPostPhase.ValueNullable?.Points ?? 0,
                        HighPoints = p.HighCollectableRewardPostPhase.ValueNullable?.Points ?? 0,
                    });
            }
        }
        return new(supplies.OrderBy(s => s.JobId).ThenBy(s => s.Level).ThenBy(s => s.RecipeId).ToArray());
    }

    // Achievement keys 827–837 are Skyward Saw through Skyward Rod in ClassJob order.
    // Read each threshold from Data[0], independently of the client's language.
    private static Dictionary<uint, SkywardTiers> ReadTiers()
    {
        var tiers = new Dictionary<uint, SkywardTiers>();
        var achievements = Services.Data.GetExcelSheet<Achievement>();
        for (uint job = 8; job <= 18; job++)
        {
            uint id = 2489 + (job - 8) * 3, key = 827 + job - 8;
            if (achievements.GetRowOrDefault(id) is not { } a || achievements.GetRowOrDefault(id + 1) is not { } b ||
                achievements.GetRowOrDefault(id + 2) is not { } c || a.Key.RowId != key || b.Key.RowId != key || c.Key.RowId != key) continue;
            var first = a.Data[0].RowId;
            var second = b.Data[0].RowId;
            var third = c.Data[0].RowId;
            if (first > 0 && first < second && second < third && third <= int.MaxValue)
                tiers[job] = new(c.RowId, (int)first, (int)second, (int)third);
        }
        return tiers;
    }
}
