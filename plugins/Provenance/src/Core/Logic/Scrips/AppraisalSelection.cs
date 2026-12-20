using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Scrips;

internal readonly record struct AppraisalRow(int TreeIndex, uint CallbackIndex, uint RawItemId)
{
    public bool IsItem(uint item) => item is > 0 and < 500_000 && (RawItemId == item || RawItemId == 500_000 + item);
}

internal static class AppraisalSelection
{
    public const int OffScreen = -1;

    // Match multiplicities too. A recycled row must not appear twice if only one slot has that rating.
    public static bool ContainsCopies(IReadOnlyList<int> all, IReadOnlyList<int> subset)
    {
        var unmatched = all.ToList();
        foreach (var rating in subset)
            if (rating != OffScreen && !unmatched.Remove(rating)) return false;
        return true;
    }

    // The slot array and the visible rows can use different orders. Mixed offers need independent row ratings.
    public static (bool Readable, int? Index) SelectCopy(IReadOnlyList<int> offered, IReadOnlyList<int>? rendered, ReadOnlySpan<bool> disabled,
        int selected, IReadOnlyList<int> available, int minimum)
    {
        if (offered.Count == 0 || offered.Count != disabled.Length) return default;
        bool Pays(int rating) => rating >= minimum && available.Contains(rating);
        var rows = offered;
        if (!offered.All(Pays))
        {
            if (rendered == null || offered.Count != rendered.Count || rendered.All(r => r == OffScreen)
                || !ContainsCopies(offered, rendered)) return default;
            rows = rendered;
        }
        int? first = null;
        for (var i = 0; i < rows.Count; ++i)
        {
            if (rows[i] == OffScreen || disabled[i] || !Pays(rows[i])) continue;
            if (i == selected) return (true, i);
            first ??= i;
        }
        return (true, first);
    }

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
