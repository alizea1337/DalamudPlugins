using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Scrips;

internal readonly record struct AppraisalRow(int TreeIndex, uint CallbackIndex, uint RawItemId)
{
    public bool IsItem(uint item) => item is > 0 and < 500_000 && (RawItemId == item || RawItemId == 500_000 + item);
}

internal static class AppraisalSelection
{
    public static AppraisalRow? Find(uint wanted, IReadOnlyList<AppraisalRow> rows)
    {
        AppraisalRow? match = null;
        foreach (var row in rows)
        {
            if (!row.IsItem(wanted)) continue;
            if (match != null) return null;
            match = row;
        }
        return match is { } single && rows.Count(row => row.CallbackIndex == single.CallbackIndex) == 1 ? single : null;
    }

    public static bool CanTrade(uint wanted, AppraisalRow? row, int selected, IReadOnlyList<uint> offered)
        => row is { } target && target.IsItem(wanted) && target.TreeIndex == selected
            && offered.Count > 0 && offered.All(item => item == wanted);
}
