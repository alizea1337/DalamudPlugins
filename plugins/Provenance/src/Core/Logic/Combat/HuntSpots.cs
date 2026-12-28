using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Combat;

/// <summary>
/// Which of a monster's spawn areas the hunt goes to next, and on which ground. The areas are known by X and Z only, so a trip
/// aims at the floor nearest the character's height; in a zone of floating islands that can be a ledge no way leads to (0.36.2
/// report, Mists biast in The Churning Mists). A trip that can't get there is tried once more on the ground above the area's
/// centre (what a monster flying over it is above); an area no trip reaches is left out for the rest of the hunt, and when none
/// is left the hunt gives up at once instead of going round them again. While the drops keep coming in, the rounds start over
/// (<see cref="Counted"/>): a long order goes on as long as its areas give something.
/// </summary>
/// <param name="rounds">How often each area is searched without a new drop.</param>
internal sealed class HuntSpots(int count, int rounds = HuntSpots.Rounds)
{
    /// <summary>Rounds over the areas that are reached, searching each, without a new drop before a drop hunt gives up on finding the monster.</summary>
    public const int Rounds = 3;
    /// <summary>One extra local wait per drop order (again after each new drop), rather than doing nothing at every empty spot.</summary>
    public static readonly TimeSpan RespawnSearch = TimeSpan.FromSeconds(90);

    private readonly HashSet<int> lost = new();
    private readonly HashSet<int> fromAbove = new();
    private int index;
    private int end = count * rounds;
    private (int Visit, DateTime Until)? respawn;
    private int? most;

    private bool firstTrip = true;

    public (int Spot, bool AllowShortcut)? NextTrip(Func<int, bool> recentlyFailed)
    {
        while (recentlyFailed(Spot))
            if (!TravelFailed(false)) return null;
        var trip = (Spot, firstTrip);
        firstTrip = false;
        return trip;
    }

    /// <summary>Once the normal search is empty, the last reachable spot of a sweep gets one bounded local respawn window.</summary>
    public bool WaitForRespawn(DateTime now)
    {
        if (respawn is { } started) return index == started.Visit && now < started.Until;
        for (var ahead = 1; Spot + ahead < count && index + ahead < end; ahead++)
            if (!lost.Contains(Spot + ahead)) return false;
        respawn = (index, now + RespawnSearch);
        return true;
    }

    /// <summary>
    /// How many of the drop there are now. More than ever before in this order: the areas still give it, so the rounds and the
    /// respawn wait start over from the area in hand. Kills alone don't count: a monster that never drops the item would be
    /// farmed without end. The highest count is what's compared with, as bags still loading read as empty.
    /// </summary>
    public void Counted(int have)
    {
        if (have > most)
        {
            index %= count;
            // Never less than one whole round from here, ending back at this area: its monsters may stand there again by then.
            end = Math.Max(count * rounds, index + count + 1);
            respawn = null;
        }
        most = Math.Max(have, most ?? have);
    }

    /// <summary>The area to go to (an index into the order's spawn areas).</summary>
    public int Spot => index % count;

    /// <summary>No area could be reached (as opposed to areas searched without finding the monster).</summary>
    public bool NoneReached => lost.Count >= count;

    /// <summary>The other areas still to come before the hunt gives up, without those no trip reaches.</summary>
    public int OthersLeft
    {
        get
        {
            var left = 0;
            for (var ahead = 1; ahead < count && index + ahead < end; ahead++)
                if (!lost.Contains((index + ahead) % count)) left++;
            return left;
        }
    }

    /// <summary>The trip aims at the top ground at the area's centre, not the floor nearest the character's height.</summary>
    public bool FromAbove => fromAbove.Contains(Spot);

    /// <summary>
    /// The trip to <see cref="Spot"/> failed. True: go again, to the same area on the ground above when that is other ground
    /// (<paramref name="otherGroundAbove"/>) and wasn't tried yet, else to the next area; false: no area is left.
    /// </summary>
    public bool TravelFailed(bool otherGroundAbove)
    {
        if (!FromAbove && otherGroundAbove)
        {
            fromAbove.Add(Spot);
            return true;
        }
        lost.Add(Spot);
        return Advance();
    }

    /// <summary>The area was reached and searched without finding the monster. True: on to the next area; false: give up.</summary>
    public bool NotFound() => Advance();

    private bool Advance()
    {
        do
        {
            index++;
            // The areas meant to come last in the only round had no way to them: the respawn wait is still due, at the next one that has.
            var last = rounds == 1 && respawn == null && lost.Count > 0 ? end + count : end;
            if (NoneReached || index >= last) return false;
        } while (lost.Contains(Spot));
        return true;
    }
}

/// <summary>Exhausted routes stay out of subsequent hunt orders for five minutes. Spawn centres come from the mob table.</summary>
internal sealed class HuntRouteFailures
{
    private readonly List<(uint Territory, Vector2 Centre, DateTime Until)> failed = new();

    public bool Avoid(uint territory, Vector2 centre, DateTime now)
        => failed.Exists(f => f.Territory == territory && f.Centre == centre && now < f.Until);

    public void Record(uint territory, Vector2 centre, DateTime now)
    {
        failed.RemoveAll(f => f.Until <= now || f.Territory == territory && f.Centre == centre);
        failed.Add((territory, centre, now.AddMinutes(5)));
    }
}
