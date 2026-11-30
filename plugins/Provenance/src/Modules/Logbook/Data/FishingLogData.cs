using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Modules.Logbook.Logic;

namespace Provenance.Modules.Logbook.Data;

/// <summary>All species shown in the player's log, including those from ocean fishing voyages.</summary>
internal sealed record FishingLogData(IReadOnlyList<LogEntry> Entries)
{
    public static FishingLogData Read()
    {
        var items = Services.Data.GetExcelSheet<Item>();
        var entries = new List<LogEntry>();
        foreach (var row in Services.Data.GetExcelSheet<FishParameter>())
            if (row.RowId < FishingRecords.SpearfishStart && FishingRecords.Listed(row.RowId, row.Item.RowId, row.IsInLog))
                Add(row.RowId, row.Item.RowId, row.GatheringItemLevel.ValueNullable?.GatheringItemLevel ?? 0,
                    row.OceanStars > 0 ? "Ocean Fishing" : null);
        foreach (var row in Services.Data.GetExcelSheet<SpearfishingItem>())
            if (row.RowId >= FishingRecords.SpearfishStart && FishingRecords.Listed(row.RowId, row.Item.RowId, row.IsVisible))
                Add(row.RowId, row.Item.RowId, row.GatheringItemLevel.ValueNullable?.GatheringItemLevel ?? 0);
        return new FishingLogData(entries.OrderBy(e => e.Level).ThenBy(e => e.Id).ToArray());

        void Add(uint id, uint itemId, int level, string? expedition = null)
        {
            if (items.GetRowOrDefault(itemId) is { } item)
                entries.Add(new LogEntry(id, itemId, FishAccess.Fisher, level, item.Name.ExtractText(), Expedition: expedition));
        }
    }
}
