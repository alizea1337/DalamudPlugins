using System;
using System.Collections.Generic;
using Lumina.Excel.Sheets;

namespace Provenance.Core.Data;

/// <summary>Looks up a materia by its inventory item ID across all grades in the game sheet.</summary>
internal static class MateriaItems
{
    private static readonly Lazy<Dictionary<uint, (uint Param, int Grade)>> ByItem = new(Load);

    /// <summary>The BaseParam and zero-based grade, or (0, -1) for an item outside the materia sheet.</summary>
    public static (uint Param, int Grade) Find(uint itemId) => ByItem.Value.GetValueOrDefault(itemId, (0u, -1));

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
