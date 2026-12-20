using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Scrips;

internal enum AppraisalCopyStep { Wait, Scroll, Select, Trade, Review }
internal readonly record struct AppraisalCopy(AppraisalCopyStep Step, int Index = -1);

/// <summary>One item selection in the appraiser. Only page coverage survives a scroll. Never
/// authorise a trade from a previous page, a cached rating or a click sent by the plugin.</summary>
internal sealed class AppraisalCopies
{
    private readonly HashSet<int> seen = new();
    private int requested = -1;
    private int scrollingTo = -1;

    public void Reset()
    {
        seen.Clear();
        requested = scrollingTo = -1;
    }

    /// <summary>The shop could take a copy the plan keeps: a paying copy in the bags whose rating no spare copy shares,
    /// while a spare one pays. Checked before travel and before each trade, so the item stays out of the visit.</summary>
    public static bool SavedCopyAtRisk(IReadOnlyList<int> have, IReadOnlyList<int> spare, int minimum)
        => spare.Any(r => r >= minimum) && have.Any(r => r >= minimum && !spare.Contains(r));

    public AppraisalCopy Read(IReadOnlyList<int> offered, IReadOnlyList<int>? visible, ReadOnlySpan<bool> disabled,
        int selected, IReadOnlyList<int> have, IReadOnlyList<int> spare, int minimum)
    {
        if (offered.Count is 0 or > 100 || offered.Count != disabled.Length ||
            !AppraisalSelection.ContainsCopies(have, offered) || !spare.Any(r => r >= minimum)) return default;

        // The list highlight is not a receipt from the shop. Check the physical bag slots independently:
        // every copy the shop could accept must leave the starting ratings intact, even if its own
        // selection differs from the list's. This also covers a capped offer that omits some slots.
        if (SavedCopyAtRisk(have, spare, minimum)) return new(AppraisalCopyStep.Review);
        var (readable, choice) = AppraisalSelection.SelectCopy(offered, visible, disabled, selected, spare, minimum);
        if (!readable) return default;
        if (requested >= 0)
            return choice == requested && selected == requested ? new(AppraisalCopyStep.Trade) : default;
        if (choice is { } copy)
        {
            if (copy == selected) return new(AppraisalCopyStep.Trade);
            requested = copy;
            return new(AppraisalCopyStep.Select, copy);
        }

        if (visible == null) return default;
        for (var i = 0; i < visible.Count; ++i)
            if (visible[i] != AppraisalSelection.OffScreen) seen.Add(i);
        if (scrollingTo >= 0 && !seen.Contains(scrollingTo)) return default;
        for (var i = 0; i < visible.Count; ++i)
        {
            if (seen.Contains(i) || disabled[i]) continue;
            scrollingTo = i;
            return new(AppraisalCopyStep.Scroll, i);
        }
        return default;
    }
}
