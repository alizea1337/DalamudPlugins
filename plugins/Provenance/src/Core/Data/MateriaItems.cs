using System;
using System.Collections.Generic;
using Lumina.Excel.Exceptions;
using Lumina.Excel.Sheets;

namespace Provenance.Core.Data;

/// <summary>Looks up a materia by its inventory item ID across all grades in the game sheet.</summary>
internal static class MateriaItems
{
    private static readonly Lazy<Dictionary<uint, (uint Param, int Grade)>> Items = new(Load);
    private static readonly Lazy<IReadOnlyDictionary<uint, (uint Param, int Grade)>> RewardItems = new(ForRewards);

    /// <summary>The full index for catalogues that require a compatible materia sheet.</summary>
    public static IReadOnlyDictionary<uint, (uint Param, int Grade)> ByItem => Items.Value;

    /// <summary>The stat used to choose a quest reward, or zero when the materia data is unavailable.</summary>
    public static uint StatForReward(uint itemId) => RewardItems.Value.GetValueOrDefault(itemId).Param;

    private static IReadOnlyDictionary<uint, (uint Param, int Grade)> ForRewards()
    {
        try { return ByItem; }
        catch (Exception e) when (e is SheetNotFoundException or MismatchedColumnHashException or UnsupportedLanguageException or NotSupportedException)
        {
            Services.Log.Warning(e, "Couldn't read the Materia sheet. Quest rewards will use gil and vendor prices.");
            return new Dictionary<uint, (uint, int)>();
        }
    }

    private static Dictionary<uint, (uint Param, int Grade)> Load()
    {
        var result = new Dictionary<uint, (uint Param, int Grade)>();
        foreach (var row in Services.Data.GetExcelSheet<Materia>())
            for (var grade = 0; grade < row.Item.Count; grade++)
            {
                var id = row.Item[grade].RowId;
                if (id != 0) result[id] = (row.BaseParam.RowId, grade);
            }
        return result;
    }
}
