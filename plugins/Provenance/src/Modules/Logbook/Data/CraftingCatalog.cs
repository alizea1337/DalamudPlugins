using System.Collections.Generic;
using Lumina.Excel.Sheets;
using Provenance.Modules.Logbook.Logic;

namespace Provenance.Modules.Logbook.Data;

internal static class CraftingCatalog
{
    public static CraftingBook Read() => new(NotebookEntries());

    private static IEnumerable<LogEntry> NotebookEntries()
    {
        var recipes = Services.Data.GetExcelSheet<Recipe>();
        var items = Services.Data.GetExcelSheet<Item>();
        foreach (var page in Services.Data.GetExcelSheet<RecipeNotebookList>())
        foreach (var slot in page.Recipe)
        {
            if (!CraftingBook.HasCompletionMark(slot.RowId) || recipes.GetRowOrDefault(slot.RowId) is not { } recipe ||
                recipe.CraftType.RowId > 7 || recipe.ItemResult.RowId == 0 || items.GetRowOrDefault(recipe.ItemResult.RowId) is not { } item)
                continue;
            var name = item.Name.ExtractText();
            if (name.Length > 0 && recipe.RecipeLevelTable.ValueNullable is { } level)
                yield return new LogEntry(recipe.RowId, item.RowId, recipe.CraftType.RowId + 8, level.ClassJobLevel, name);
        }
    }
}
