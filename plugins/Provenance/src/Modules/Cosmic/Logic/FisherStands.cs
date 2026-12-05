using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Fishing;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>What a fisher's mission does after a fishing session ended.</summary>
public enum FisherNext : byte
{
    /// <summary>Fish again from the same stand (a new session).</summary>
    Fish,
    /// <summary>Another stand of the hole.</summary>
    NextStand,
    /// <summary>The mission's limited bait is used up (a stop rule ends it).</summary>
    BaitOut,
    /// <summary>No fish at the hole counts any more, yet the mission wants more (a stop rule ends it).</summary>
    NothingLeft,
    /// <summary>Every fish the mission asks for is caught by the tally.</summary>
    FishIn,
    /// <summary>A problem a retry won't fix: the mission stops with the reason.</summary>
    Fail,
}

/// <summary>
/// Where a fisher's own mission stands and what it does when a fishing session ends (pure). Stands come from the
/// shipped table (<see cref="CosmicRouteTable.FishingAt"/>): the one that worked last time first, else the nearest one
/// not tried in vain this mission; after wary fish one at least <see cref="SpotStands.MinRelocation"/> yalms away.
/// </summary>
public static class FisherStands
{
    /// <summary>Stand moves a mission makes (wary fish, a hole that's done, a stand that can't cast) before it stops.</summary>
    public const int MaxMoves = 6;

    /// <summary>Fresh sessions at the same stand (bait left after an out-of-bait, a session over too early) before it stops.</summary>
    public const int MaxRestarts = 3;

    /// <summary>A remembered stand is the table's stand within this many yalms of it.</summary>
    public const float SameStand = 1.5f;

    /// <summary>The game's rotation that faces a stand's point to face (0 faces +Z, π/2 faces +X).</summary>
    public static float Facing(FishingStand stand)
    {
        var d = stand.Facing - stand.Position;
        return MathF.Atan2(d.X, d.Z);
    }

    /// <summary>The table's stand at a remembered position, or -1.</summary>
    public static int Matching(IReadOnlyList<FishingStand> stands, Vector3 remembered)
    {
        var best = -1;
        var bestDistance = SameStand;
        for (var i = 0; i < stands.Count; i++)
        {
            var d = Vector3.Distance(stands[i].Position, remembered);
            if (d <= bestDistance) { best = i; bestDistance = d; }
        }
        return best;
    }

    /// <summary>
    /// The stand to go to: after wary fish (<paramref name="waryFrom"/>), one far enough from there; otherwise the
    /// remembered one when it hasn't failed this mission, else the nearest to <paramref name="from"/> that hasn't. -1
    /// when every stand failed.
    /// </summary>
    public static int Choose(IReadOnlyList<FishingStand> stands, Vector3? from, ICollection<int> failed, Vector3? remembered = null, Vector3? waryFrom = null)
    {
        var positions = stands.Select(s => s.Position).ToList();
        if (waryFrom is { } wary)
        {
            var away = SpotStands.Relocate(positions, wary, failed.Contains);
            if (away >= 0) return away;
        }
        if (remembered is { } r && Matching(stands, r) is var known and >= 0 && !failed.Contains(known)) return known;
        return SpotStands.First(positions, from, failed.Contains);
    }

    /// <summary>
    /// What follows a session's end: enough fish (by the tally) → <see cref="FisherNext.FishIn"/>; wary fish, a hole done
    /// for a while, or no cast from here → another stand, until <see cref="MaxMoves"/>; out of bait → the stop rule
    /// for limited bait (or, with bait left, fish on; with bait that shouldn't run out, a problem); nothing left that
    /// counts → <see cref="FisherNext.NothingLeft"/>; a failure or anything else → <see cref="FisherNext.Fail"/>.
    /// </summary>
    /// <param name="left">How many more fish the tally wants.</param>
    /// <param name="baitLeft">The mission's bait still in the bags.</param>
    /// <param name="limitedBait">The mission hands out limited bait.</param>
    /// <param name="moves">Stand moves made so far this mission.</param>
    /// <param name="restarts">Fresh sessions at this stand so far.</param>
    /// <param name="failure">The angler's failure, if it had one.</param>
    public static (FisherNext Next, string Reason) AfterSession(CatchEnd end, int left, int baitLeft, bool limitedBait, int moves, int restarts, string? failure)
    {
        if (failure != null) return (FisherNext.Fail, failure);
        var keptStopping = L("Fishing kept stopping at the same place to stand");
        switch (end)
        {
            case CatchEnd.Done:
                if (left <= 0) return (FisherNext.FishIn, L("every fish it asks for is caught"));
                return restarts >= MaxRestarts ? (FisherNext.Fail, keptStopping) : (FisherNext.Fish, L("the session ended early"));
            case CatchEnd.Wary:
            case CatchEnd.Amiss:
            case CatchEnd.CantCast:
                if (moves >= MaxMoves) return (FisherNext.Fail, L("Couldn't keep fishing at the mission's places to stand"));
                return (FisherNext.NextStand, end switch
                {
                    CatchEnd.Wary => L("the fish became wary"),
                    CatchEnd.Amiss => L("the fish sense something amiss"),
                    _ => L("the line can't be cast here"),
                });
            case CatchEnd.NoBait:
                if (baitLeft > 0) return restarts >= MaxRestarts ? (FisherNext.Fail, keptStopping) : (FisherNext.Fish, L("bait is still in the bags"));
                return limitedBait ? (FisherNext.BaitOut, L("the mission's bait ran out")) : (FisherNext.Fail, L("The mission's bait ran out"));
            case CatchEnd.NoTargets:
                return (FisherNext.NothingLeft, L("no fish left at the hole counts for it"));
            default:
                return (FisherNext.Fail, L("Fishing stopped"));
        }
    }
}
