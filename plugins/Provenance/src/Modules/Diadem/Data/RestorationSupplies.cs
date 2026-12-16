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

    internal static Dictionary<uint, SkywardTiers> ReadTiers()
    {
        try
        {
            return SkywardTiers.Find(Services.Data.GetExcelSheet<Achievement>()
                .Where(a => a.Type == 1 && a.Key.RowId != 0 && a.AchievementCategory.RowId != 0)
                .Select(a => new SkywardAchievement(a.RowId, a.Key.RowId, a.AchievementCategory.RowId,
                    a.AchievementTarget.ValueNullable is { Type: 2 } target ? target.Value : 0, a.Data[0].RowId)));
        }
        catch (System.Exception ex)
        {
            // A missing sheet must not prevent the rest of the catalogue from loading.
            Services.Log.Warning("Could not read Skyward achievements ({Type})", ex.GetType().Name);
            return [];
        }
    }
}
