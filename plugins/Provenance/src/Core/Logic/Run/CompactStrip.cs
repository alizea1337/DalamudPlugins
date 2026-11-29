using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Run;

/// <summary>What a module's compact view says about itself, for choosing whose strip the small window shows.</summary>
/// <param name="Active">Its activity is under way: the strip is its own.</param>
/// <param name="Holds">
/// Not under way, but not back to idle either (the order run's result is still showing): it keeps the strip from a
/// view that merely ran last or is set up.
/// </param>
/// <param name="LastLoop">
/// The word its run leaves in the settings when it starts, if the strip goes back to it for having run last
/// ("deliveries", "tribes"). Null: it is never picked for that.
/// </param>
/// <param name="SetUp">With nothing under way, held or remembered, it has something to show.</param>
public readonly record struct CompactClaim(bool Active, bool Holds, string? LastLoop, bool SetUp);

public static class CompactStrip
{
    /// <summary>
    /// Whose strip shows, as an index into <paramref name="claims"/> (the modules' views in the order the modules were
    /// added), or -1 when none has anything to show. In this order: the one under way; else one that still holds the
    /// strip; else the one that ran last (<paramref name="lastLoop"/>); else one that is set up. Each question is
    /// asked of the last added first, so of two that say yes the later module's shows.
    /// </summary>
    public static int Pick(IReadOnlyList<CompactClaim> claims, string? lastLoop)
    {
        int Last(Func<CompactClaim, bool> says)
        {
            for (var i = claims.Count - 1; i >= 0; i--)
                if (says(claims[i])) return i;
            return -1;
        }

        var pick = Last(c => c.Active);
        if (pick < 0) pick = Last(c => c.Holds);
        if (pick < 0) pick = Last(c => c.LastLoop != null && c.LastLoop == lastLoop);
        if (pick < 0) pick = Last(c => c.SetUp);
        return pick;
    }
}
