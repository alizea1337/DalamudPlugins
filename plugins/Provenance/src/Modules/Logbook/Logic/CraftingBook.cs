using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Logbook.Logic;

internal sealed class CraftingBook(IEnumerable<LogEntry> pages)
{
    // QuestManager.CompletedRecipes is indexed by the ordinary recipe series. The special series has no first-craft marks.
    public static bool HasCompletionMark(uint recipeId) => recipeId is > 0 and < 30_000;

    public IReadOnlyList<LogEntry> Entries { get; } = pages.Where(e => HasCompletionMark(e.Id)).DistinctBy(e => e.Id).ToArray();
}
