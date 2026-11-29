using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>
/// Which of the plan's visits join the one under way for their accepts, so their dailies are one batch: the same
/// giver's dailies on another class (the plan has a visit per class), and the society's other givers close by in the
/// same zone (the Ixal have one per rank, side by side). No game calls.
/// </summary>
public static class VisitChain
{
    /// <summary>Givers of one society this close together (yalms, same zone) are visited together.</summary>
    public const float NearbyGivers = 80f;

    /// <summary>The next visit after <paramref name="current"/> in the plan to take into it, or null.</summary>
    /// <param name="chained">The visit is already part of this one.</param>
    /// <param name="giverLeftOut">The giver (ENpc id) is left out today.</param>
    /// <param name="open">The daily is still to accept (not accepted yet, not left out).</param>
    public static TribeVisit? Next(IReadOnlyList<TribeVisit> visits, TribeVisit current, Func<TribeVisit, bool> chained, Func<uint, bool> giverLeftOut,
        Func<PlannedQuest, bool> open)
    {
        var after = false;
        foreach (var w in visits)
        {
            if (!after) { after = ReferenceEquals(w, current); continue; }
            if (chained(w) || giverLeftOut(w.Giver.NpcId)) continue;
            if (w.Tribe.Id != current.Tribe.Id || w.Giver.Territory != current.Giver.Territory) continue;
            if (w.Giver.NpcId != current.Giver.NpcId && Vector3.Distance(w.Giver.Position, current.Giver.Position) > NearbyGivers) continue;
            if (w.InJournal.Any() || !w.ToAccept.Any(open)) continue;
            return w;
        }
        return null;
    }
}
