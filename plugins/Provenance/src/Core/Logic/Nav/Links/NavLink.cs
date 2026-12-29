using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Links;

/// <summary>
/// One way across a zone that isn't walked, as the search above the map uses it: interact with <see cref="Holder"/>
/// at <see cref="From"/> (talk, a menu, a Yes/No or the aethernet's list) and the character stands at <see cref="To"/>.
/// One way. Made from the shipped table by <see cref="ZoneLinks"/>.
/// </summary>
/// <param name="Id">The link's own number: a warp's <c>Warp</c> row, or a number of a network's two stops (top bit set).</param>
/// <param name="Warp">The <c>Warp</c> row whose name is the menu entry and whose question is the one Yes/No answered; 0 for a network.</param>
/// <param name="Stop">A network's stop gone to: its <c>Aetheryte</c>, <c>HousingAethernet</c> or <c>WKSAetheryte</c> row; 0 for a warp.</param>
/// <param name="Place">The <c>PlaceName</c> row the menu or the aethernet's list shows for <see cref="Stop"/>; 0 for a warp.</param>
/// <param name="Gil">What the game charges: never part of the cost (the owner's rule), said in the chat when taken.</param>
/// <param name="GoalInside">Into a building: taken only as the last link, when the goal lies inside.</param>
/// <param name="Grade">Cosmic Exploration: the development grade from which it exists (its holder is there only then).</param>
/// <param name="NewInstance">A loading screen into another instance of the same zone (a ward's other half).</param>
/// <param name="FromStop">A network's stop left from (its row); 0 for a warp.</param>
/// <param name="Name">The English menu text or nothing, for the debug log.</param>
public sealed record NavLink(uint Id, uint Territory, LinkTableKind Kind, LinkHolder Holder, Vector3 From, Vector3 To, uint Warp, uint Stop, uint Place,
    int Gil, IReadOnlyList<uint> Quests, bool GoalInside, int Grade, bool NewInstance, uint FromStop, string Name)
{
    /// <summary>
    /// What taking it costs the search, in yalms: the time from the first word with the holder to standing at the other
    /// end (<see cref="NavFilter.InteractionSeconds"/>) at running speed. A teleport's distance and the gil don't count.
    /// </summary>
    public float Cost => NavFilter.InteractionSeconds(LinkTable.GroundKind(Kind)) * NavFilter.RunSpeed;

    /// <summary>Taking it costs gil: left out of a trip for another plugin and of the shipped travel times.</summary>
    public bool Paid => Gil > 0;

    internal bool IsLift => LinkTable.GroundKind(Kind) == LinkKind.Lift;

    /// <summary>A network's stop gone to is only arrived at (a town's gate or landing): nothing there to attune.</summary>
    public bool ToGate { get; init; }

    /// <summary>The level a warp asks for; 0: none.</summary>
    public int Level { get; init; }

    /// <summary>The quest (a <c>Quest</c> row) after which nobody stands at the holder's place any more; 0: it stays.</summary>
    public uint GoneAfter { get; init; }

    /// <summary>A plain word for the kind, for the player ("the lift", "the ferry").</summary>
    public string What => Kind switch
    {
        LinkTableKind.Lift => L("the lift"),
        LinkTableKind.Ferry => L("the ferry"),
        LinkTableKind.Interior => L("the door"),
        LinkTableKind.Teleporter => L("the transporter"),
        LinkTableKind.Elevator => L("the elevator"),
        LinkTableKind.Shard => L("the aethernet"),
        LinkTableKind.HousingShard => L("the district's aethernet"),
        LinkTableKind.Cosmoliner => L("the cosmoliner"),
        _ => L("the link"),
    };

    /// <summary>A pad: this near its centre the character is inside its trigger, and the walk stops for the ride.</summary>
    public float PadStop { get; init; } = 3.2f;

    /// <summary>A pad: a character put down this near <see cref="To"/> across has landed.</summary>
    public float PadLanding { get; init; } = 5;

    // Opposite lanes in Solution Nine are ten yalms apart, the small ones five. Keep the return pad out of the landing area.
    public bool NearPadLanding(Vector3 position)
    {
        var offset = position - To;
        return MathF.Abs(offset.Y) <= 4 && offset.X * offset.X + offset.Z * offset.Z <= PadLanding * PadLanding;
    }

    public override string ToString()
        => $"{What} {(Holder.Type == LinkTrigger.Pad ? $"(pad {Id})" : Warp != 0 ? $"(warp {Warp})" : $"({FromStop} to {Stop})")} from {NavText.Where(From)} to {NavText.Where(To)}";
}

/// <summary>A zone's links, from the shipped table.</summary>
public static class ZoneLinks
{
    /// <summary>
    /// The links with the <paramref name="fare"/> the game charges now for each warp, by its <c>Warp</c> row: a patch can put one on a
    /// ferry the table has as free. Where it isn't known (null) the table's stays.
    /// </summary>
    public static IReadOnlyList<NavLink> WithFares(IReadOnlyList<NavLink> links, Func<uint, int?> fare)
        => links.Select(l => l.Warp != 0 && fare(l.Warp) is { } gil ? l with { Gil = gil } : l).ToList();

    /// <summary>The links with the <paramref name="level"/> the game asks for now at each warp, by its <c>Warp</c> row; none where it isn't known (null).</summary>
    public static IReadOnlyList<NavLink> WithLevels(IReadOnlyList<NavLink> links, Func<uint, int?> level)
        => links.Select(l => l.Warp != 0 && level(l.Warp) is { } needed and > 0 ? l with { Level = needed } : l).ToList();

    // From the game's Story sheet: whoever holds these three warps stands there for a stretch of the story only, and from this quest on
    // another holder of the same way does (131299, 131271 and 131272). Not in links.json, as the shipped travel times are bound to its bytes.
    private static uint GoneAfter(uint warp) => warp switch
    {
        131254 => 68572, // Virdjala, in the Fringes
        131277 or 131278 => 68077, // the gate of Specula Imperatoris, in the Peaks
        _ => 0,
    };

    /// <summary>
    /// Every link of <paramref name="territory"/>: each warp as it is, and from each stop of a network (an aethernet,
    /// the cosmoliners) to every other one; never from a stop that is only arrived at (a field gate).
    /// </summary>
    public static IReadOnlyList<NavLink> Of(LinkTable table, uint territory)
    {
        var links = new List<NavLink>();
        foreach (var w in table.Warps)
        {
            if (w.Territory != territory) continue;
            links.Add(new NavLink(w.Warp, w.Territory, w.Kind, w.Holder, w.From, w.To, w.Warp, 0, 0, w.Gil, w.Quests, w.GoalInside, w.Grade, false, 0, w.Menu) { GoneAfter = GoneAfter(w.Warp) });
        }
        foreach (var n in table.Networks)
        {
            if (n.Territory != territory) continue;
            foreach (var from in n.Stops)
            {
                if (from.ArrivalOnly) continue;
                foreach (var to in n.Stops)
                {
                    if (ReferenceEquals(from, to) || to.Row == from.Row) continue;
                    links.Add(new NavLink(NetworkId(n.Territory, n.Kind, from.Row, to.Row), n.Territory, n.Kind, from.Trigger, from.At, to.Arrival, 0, to.Row, to.Place,
                        0, Array.Empty<uint>(), false, Math.Max(from.Grade, to.Grade), from.Half != to.Half, from.Row, "") { ToGate = to.ArrivalOnly });
                }
            }
        }
        // Solution Nine has no Warp rows for these rides. LVD_Path in the installed zone layout
        // pairs each trigger (49) with a path (65) and a landing (40). Return pads are offset.
        // Confirmed in game (#75): only the east outbound ride, 10611851. The other five lanes (10611861, 10611862,
        // 10611864, 10611868, 10611881) are derived from the same layout data and the offset of the return pads, and have not been ridden yet:
        // a missed lane there is reported by LinkTake as "put the character down elsewhere", which is how a wrong one shows.
        if (territory == 1186)
        {
            Pad(10611851, new(146.6f, .55f, 5), new(220, 60.7f, 5));
            Pad(10611861, new(220, 60.7f, -5), new(146.6f, .55f, -5));
            Pad(10611862, new(5, .5f, -117), new(5, 36.7f, -170));
            Pad(10611864, new(-5, 36.7f, -170), new(-5, .5f, -117));
            // Half the size of the others: the trigger reaches 1.9 yalms from its centre instead of 3.9.
            Pad(10611868, new(-218.77f, 1.08f, -67.73f), new(-224.55f, 36.1f, -73.54f), stop: 1.5f, landing: 3);
            Pad(10611881, new(-228.07f, 36.1f, -70.04f), new(-222.28f, 1.08f, -64.18f), stop: 1.5f, landing: 3);
        }
        return links;

        void Pad(uint instance, Vector3 from, Vector3 to, float stop = 3.2f, float landing = 5)
            => links.Add(new NavLink(instance, territory, LinkTableKind.Lift, new(LinkTrigger.Pad, instance),
                from, to, 0, 0, 0, 0, [], false, 0, false, 0, "") { PadStop = stop, PadLanding = landing });
    }

    /// <summary>A network link's number: the same on every PC, its top bit set so it never meets a warp's row.</summary>
    private static uint NetworkId(uint territory, LinkTableKind kind, uint from, uint to)
    {
        var hash = Fnv.Start();
        hash.Add((int)territory);
        hash.Add((int)kind);
        hash.Add((int)from);
        hash.Add((int)to);
        var v = hash.Value;
        return 0x8000_0000u | (uint)((v ^ (v >> 32)) & 0x7FFF_FFFF);
    }
}
