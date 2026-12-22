using System.Collections.Generic;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// NPCs (and quest portals) the way to was refused for a passing reason (a plan that timed out, a zone change): that says little about
/// the NPC, so the same trip is asked for once more before it is passed over for another one, often in another city. Once each a visit.
/// </summary>
internal sealed class SecondTries
{
    private readonly HashSet<uint> had = [];

    /// <summary>A new visit: every NPC gets its second try again.</summary>
    public void Reset() => had.Clear();

    /// <summary>True when this NPC gets the same trip once more; it is used up with that.</summary>
    /// <param name="askedForTicket">The trip put the game's ticket question to the player: the same trip could ask for a payment again.</param>
    public bool Take(uint npc, bool passing, bool askedForTicket) => passing && !askedForTicket && had.Add(npc);
}
