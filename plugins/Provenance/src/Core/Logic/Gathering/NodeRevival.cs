using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Gathering;

/// <summary>
/// Brings back a regular node that was used up while its item is still needed. A node comes back once others of its group have been
/// used up, and an item the game ties to one or a few of the group's points never gets that by itself (0.60.0 report: Hardsilver Ore,
/// one of six points: a visit's worth of ore, then dropped). So the group's other points are gathered, up to
/// <see cref="Enough"/> of them, and the item's own spots are looked at again. Bounded: once until the item's own node has
/// given some again, and <see cref="Limit"/> at most.
/// </summary>
internal sealed class NodeRevival
{
    /// <summary>Other nodes of a group used up before the first is taken to be back (starting value; a smaller group: all of them).</summary>
    public const int Enough = 4;
    /// <summary>The longest one goes on (starting value: four nodes take about two minutes).</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(4);

    private (uint Item, uint Group) current;
    private int needed, usedUp;
    private DateTime until;
    private readonly HashSet<uint> opened = [];
    private readonly HashSet<(uint Item, uint Group)> tried = [];

    /// <summary>Starts on the group's other points; false when there are none known, or it was tried since the item's own node last gave some.</summary>
    /// <param name="others">The known spots of the group's points that don't give the item.</param>
    public bool Begin(uint item, uint group, IReadOnlyCollection<GatheringSpot> others, DateTime now)
    {
        if (others.Count == 0 || !tried.Add((item, group))) return false;
        current = (item, group);
        needed = Math.Min(Enough, others.Select(s => s.Point).Distinct().Count());
        until = now + Limit;
        usedUp = 0;
        opened.Clear();
        return true;
    }

    /// <summary>The group's other points are being worked for this item now.</summary>
    public bool Working(uint item, uint group, DateTime now)
        => item != 0 && current == (item, group) && usedUp < needed && now < until;

    /// <summary>A node closed at this point (whichever item it was gathered for).</summary>
    /// <param name="integrity">
    /// What the node showed last, below zero when nothing on it was seen. The gather that uses a node up is taken at 1. One left before
    /// that (by the player, for a pause, with nothing on it that fits) stays where it is and brings nothing back.
    /// </param>
    public void Closed(uint group, uint point, int integrity)
    {
        if (group == current.Group && opened.Add(point) && integrity is 0 or 1) usedUp++;
    }

    /// <summary>The node at this point had its turn on this detour.</summary>
    public bool WasOpened(uint point) => opened.Contains(point);

    /// <summary>No other point is left to look at, or the item's own node is back.</summary>
    public void End() => current = default;

    /// <summary>The item's own node was opened.</summary>
    public void NodeFound(uint item, uint group)
    {
        if (current == (item, group)) End();
    }

    /// <summary>The item's own node gave some of it: the next time it is used up, this may be tried again.</summary>
    public void Gained(uint item, uint group) => tried.Remove((item, group));

    public void Clear()
    {
        End();
        tried.Clear();
    }

    /// <summary>
    /// What to take at a node gathered only to use it up: crystals, else something the bags already hold, else, with
    /// <paramref name="roomForNew"/>, anything that gets a new stack. 0 when nothing fits: the game refuses what the bags can't take.
    /// </summary>
    public static uint Filler(IReadOnlyList<uint> items, Func<uint, bool> isCrystal, Func<uint, int> held, bool roomForNew)
        => items.FirstOrDefault(i => isCrystal(i) && held(i) < CrystalsFull) is var crystal and not 0 ? crystal
            : items.FirstOrDefault(i => !isCrystal(i) && held(i) is > 0 and < StackFull) is var topUp and not 0 ? topUp
            : roomForNew ? items.FirstOrDefault(i => !isCrystal(i)) : 0;

    /// <summary>Held of a crystal (9,999 at most) and of a stack (999) from which a node's worth may no longer fit.</summary>
    private const int CrystalsFull = 9_000, StackFull = 900;
}
