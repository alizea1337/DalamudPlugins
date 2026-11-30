using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using Provenance.Modules.Logbook.Logic;

namespace Provenance.Modules.Logbook.Data;

internal static class GatheringBookReader
{
    // Only Excel sheets are read on the catalogue worker. Character state is read later on the framework thread.
    public static GatheringBook Read()
    {
        var gathering = Services.Data.GetExcelSheet<GatheringItem>();
        var pages = Services.Data.GetExcelSheet<GatheringNotebookList>();
        var categories = Services.Data.GetExcelSheet<GatheringSubCategory>();
        var items = Services.Data.GetExcelSheet<Item>();
        var primeItems = gathering.Where(r => r.SublimeVariant.RowId != 0)
            .ToDictionary(r => r.SublimeVariant.RowId, r => r.Item.RowId);
        return new GatheringBook(Slots());

        IEnumerable<(uint, uint, GatheringDiscovery)> Slots()
        {
            foreach (var page in pages)
            {
                var job = categories.GetRowOrDefault(page.RowId)?.ClassJob.RowId ?? 0;
                foreach (var reference in page.GatheringItem.Take(page.Unknown0))
                {
                    if (reference.ValueNullable is not { } row || items.GetRowOrDefault(row.Item.RowId) is not { } item) continue;
                    var name = item.Name.ExtractText();
                    if (name.Length == 0) continue;
                    yield return (page.RowId, job, new GatheringDiscovery(row.RowId, item.RowId,
                        row.GatheringItemLevel.ValueNullable?.GatheringItemLevel ?? 0, name,
                        primeItems.GetValueOrDefault(row.RowId, item.RowId), row.Unknown0, row.PerceptionReq, item.IsCollectable));
                }
            }
        }
    }
}
