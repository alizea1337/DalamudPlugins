using System;

namespace Provenance.Modules.Deliveries.Logic;

/// <summary>Why a run ends from outside its own steps (<see cref="DeliveryRunStart.Ends"/>).</summary>
internal enum DeliveryRunEnd { None, LoggedOut, Character, Week, TimeLimit }

/// <summary>What a run was started with: its plan and counts hold for this character and week only.</summary>
internal readonly record struct DeliveryRunStart(ulong Character, long Week, DateTime At)
{
    /// <summary>
    /// A logout or another character ends the run at once. The weekly reset and the Security page's time limit wait for
    /// the node or hand-in under way (an item being crafted is finished by the run's own Stop).
    /// </summary>
    /// <param name="character">The character logged in now; 0 while it can't be read, which is no change.</param>
    /// <param name="limitMinutes">The time limit; 0 means none.</param>
    /// <param name="busy">A gathering node or a hand-in is under way.</param>
    public DeliveryRunEnd Ends(bool loggedIn, ulong character, long week, DateTime now, int limitMinutes, bool busy)
    {
        if (!loggedIn) return DeliveryRunEnd.LoggedOut;
        if (character != 0 && character != Character) return DeliveryRunEnd.Character;
        if (busy) return DeliveryRunEnd.None;
        if (week != Week) return DeliveryRunEnd.Week;
        return limitMinutes > 0 && now - At >= TimeSpan.FromMinutes(limitMinutes) ? DeliveryRunEnd.TimeLimit : DeliveryRunEnd.None;
    }
}
