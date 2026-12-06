using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>
/// The crafting log the Logbook works through: one entry per recipe with a first-craft mark. Recipes whose result is
/// a housing item are left out (the owner's ruling, Dec 2026), so they are neither counted nor crafted.
/// </summary>
internal sealed class CraftingBook(IEnumerable<LogEntry> pages, IReadOnlySet<uint>? housingItems = null)
{
    // QuestManager.CompletedRecipes is indexed by the ordinary recipe series. The special series has no first-craft marks.
    public static bool HasCompletionMark(uint recipeId) => recipeId is > 0 and < 30_000;

    public IReadOnlyList<LogEntry> Entries { get; } = pages
        .Where(e => HasCompletionMark(e.Id) && housingItems?.Contains(e.ItemId) != true)
        .DistinctBy(e => e.Id).ToArray();
}
