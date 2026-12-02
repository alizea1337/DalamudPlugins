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

    /// <summary>One named example of each stat with obtainable, working materia, for the reward picker.</summary>
    public static IEnumerable<(uint Stat, string Name, string StatName, uint Icon)> RewardFamilies()
    {
        if (RewardItems.Value.Count == 0) yield break;
        var seen = new HashSet<uint>();
        foreach (var row in Services.Data.GetExcelSheet<Materia>())
        {
            var stat = row.BaseParam.RowId;
            if (stat == 0 || seen.Contains(stat)) continue;
            for (var grade = 0; grade < row.Item.Count; grade++)
            {
                if (row.Value[grade] == 0 || row.Item[grade].RowId == 0 || row.Item[grade].ValueNullable is not { } item) continue;
                var name = item.Name.ExtractText();
                if (name.Length == 0) continue;
                // In languages with a separate grade suffix, show the family name on its own.
                if (grade == 0 && name.EndsWith(" I", StringComparison.Ordinal)) name = name[..^2];
                seen.Add(stat);
                yield return (stat, name, row.BaseParam.Value.Name.ExtractText(), item.Icon);
                break;
            }
        }
    }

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
