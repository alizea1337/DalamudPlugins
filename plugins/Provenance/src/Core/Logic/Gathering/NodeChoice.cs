using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Logic.Gathering;

/// <summary>How the gatherer ranks the nodes it could go to next (lower first). Pure, so it is tested without the game.</summary>
public static class NodeChoice
{
    internal static List<GatheringSpot> PreferShared(List<GatheringSpot> open, Dictionary<uint, int> shared)
    {
        if (shared.Count == 0 || open.Count < 2) return open;
        var most = open.Max(s => shared.GetValueOrDefault(s.Point));
        return most == 0 ? open : open.FindAll(s => shared.GetValueOrDefault(s.Point) == most);
    }

    /// <summary>One vote per outstanding item at the exact point, including when several jobs can get the item.</summary>
    internal static Dictionary<uint, int> SharedItems(IEnumerable<(uint Point, uint Item)> candidates)
    {
        var counts = new Dictionary<uint, int>();
        foreach (var (point, _) in candidates.Distinct())
            counts[point] = counts.GetValueOrDefault(point) + 1;
        return counts;
    }

    /// <summary>Break equal travel scores by the number of distinct outstanding materials at the exact point.</summary>
    internal static (GatherTarget Target, GatherPoint Point, Dictionary<uint, int> Shared)? Pick(
        List<(GatherTarget Target, GatherPoint Point, long Score)> candidates, uint preferredPoint = 0)
    {
        if (candidates.Count == 0) return null;
        var lowest = candidates.Min(c => c.Score);
        var shared = SharedItems(candidates.Select(c => (c.Point.PointId, c.Target.ItemId)));
        // A pinned first discovery can have a second slot to try. Keep all other eligible siblings as fallbacks.
        if (preferredPoint != 0 && candidates.Any(c => c.Point.PointId == preferredPoint && c.Score == lowest))
            shared[preferredPoint] = Math.Max(2, shared[preferredPoint]);
        var point = candidates.Where(c => c.Score == lowest).GroupBy(c => c.Point.PointId)
            .MaxBy(group => shared[group.Key])!;

        // Travel can visit any sibling point for the primary item. Lead with the most restricted
        // material so a nearby sibling carrying only the common material cannot draw us away.
        var primary = point.MinBy(item => candidates.Where(c => c.Target.ItemId == item.Target.ItemId && c.Point.SameSite(item.Point))
            .Select(c => c.Point.PointId).Distinct().Count());
        return (primary.Target, primary.Point, shared);
    }

    /// <summary>With this many or fewer left of an item, the node just opened is likely its last (four to six swings of one to three each).</summary>
    public const int LastNodeLeft = 12;

    /// <summary>
    /// The zone the gatherer goes to after <paramref name="item"/> is done, as far as its last choice knows: null where another item still
    /// needed is gathered in <paramref name="here"/> too, or none is left.
    /// </summary>
    /// <param name="candidates">The last choice's, with what each item still needs now.</param>
    internal static uint? NextZone(List<(GatherTarget Target, GatherPoint Point, long Score)> candidates, uint item, uint here, Func<GatherTarget, int> left)
    {
        var others = candidates.FindAll(c => c.Target.ItemId != item && left(c.Target) > 0);
        return others.Exists(c => c.Point.TerritoryId == here) ? null : Pick(others)?.Point.TerritoryId;
    }

    /// <summary>Another node has to save this much of the way for the trip to turn away from the one it heads for.</summary>
    public const double WorthTurningSeconds = 3;

    /// <summary>
    /// The node to head for among those in view that can be opened (0: none). The one headed for is kept while it is still among them:
    /// two about equally far off would take turns at being the nearest as the character moves, and it would turn each time.
    /// </summary>
    /// <param name="headedFor">The node the trip heads for already, if any.</param>
    /// <param name="open">Each node's object and its distance in yalms, without those just gathered or put aside.</param>
    public static ulong HeadFor(ulong? headedFor, IReadOnlyCollection<(ulong Id, float Yalms)> open, double yalmsPerSecond)
    {
        if (open.Count == 0) return 0;
        var nearest = open.MinBy(n => n.Yalms);
        foreach (var kept in open)
            if (kept.Id == headedFor && (kept.Yalms - nearest.Yalms) / yalmsPerSecond < WorthTurningSeconds) return kept.Id;
        return nearest.Id;
    }

    /// <summary>
    /// Whether an open timed node closes before the character can stand at it, taken at the quickest (flying all the way), so that a
    /// node there is still time for is never passed over.
    /// </summary>
    /// <param name="yalms">From the character, or from the aetheryte with <paramref name="teleport"/>; 0 when unknown.</param>
    public static bool ClosesFirst(TimeSpan openFor, bool teleport, float yalms)
        => openFor.TotalSeconds <= FastestTrip(teleport, yalms) + OpeningSeconds;

    internal static double FastestTrip(bool teleport, float yalms)
        => (teleport ? SavedPlaces.TripTime.TeleportSeconds : 0) + yalms / TripTimeModel.StartingFlySpeed;

    /// <summary>Landing and opening the node.</summary>
    public const double OpeningSeconds = 5;

    /// <summary>
    /// Timed nodes first (short windows), then a node in view (the nearer the better), then this zone, then the cheapest
    /// teleport. On a tie the node of the job the character already is wins: changing gearset takes a moment for nothing.
    /// </summary>
    /// <param name="teleportCost">Gil to teleport there (0 in this zone).</param>
    /// <param name="inView">Yalms to the node when it is in view in this zone, else null.</param>
    /// <param name="sameJob">The node is gathered by the job the character is now.</param>
    /// <param name="closesFirst">A timed node that closes before the trip ends (<see cref="ClosesFirst"/>): only when there is nothing else.</param>
    public static long Score(bool timed, int teleportCost, float? inView, bool sameJob, bool closesFirst = false)
    {
        long score = (closesFirst ? 2_000_000 : timed ? 0 : 1_000_000) + teleportCost;
        if (inView is { } yalms) score -= 100_000 - (int)yalms; // timed nodes still come first
        // Doubled so the job only ever breaks a tie: one gil of teleport cost still counts for more.
        return score * 2 + (sameJob ? 0 : 1);
    }
}
