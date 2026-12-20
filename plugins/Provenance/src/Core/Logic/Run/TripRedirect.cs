namespace Provenance.Core.Logic.Run;

/// <summary>What the trip under way is doing, read when a new goal is to be handed to it (<see cref="TripRedirect"/>).</summary>
/// <param name="Here">The zone the character stands in.</param>
/// <param name="TripZone">The zone of the trip under way.</param>
/// <param name="NewZone">The zone of the new goal.</param>
/// <param name="OrdinaryLeg">The trip is on an ordinary leg: not going to, at or through a portal, not dismounting at a giver.</param>
/// <param name="PortalAhead">The new goal is reached only through a portal.</param>
/// <param name="Giver">The trip under way or the new one goes by a quest giver's landing.</param>
/// <param name="ModeChanged">The new goal is travelled to otherwise: on foot, without flying, on a quest mount.</param>
/// <param name="Walking">The trip walks or flies in the zone (not teleporting, at a crystal or crossing a zone line).</param>
/// <param name="OwnManoeuvre">The trip is busy with a move of its own: a walk out of a building, coming down, unsticking, a walk to take off, mounting up.</param>
/// <param name="TransportEvent">A transporter's talk or ride is under way.</param>
/// <param name="NavMoving">The navigation trip of this walk is walking or flying along its way with nothing under way that has to finish first.</param>
internal readonly record struct RedirectCheck(uint Here, uint TripZone, uint NewZone, bool OrdinaryLeg, bool PortalAhead, bool Giver,
    bool ModeChanged, bool Walking, bool OwnManoeuvre, bool TransportEvent, bool NavMoving);

/// <summary>
/// A new goal for the trip under way (a quest's target came into view on the way to its marker): the trip takes it while it keeps
/// moving, the way there worked out meanwhile, instead of being stopped and started again (a mount that stops in the air each time
/// reads as a bot). Only where nothing else is under way; otherwise the trip is stopped and started again as before.
/// </summary>
internal static class TripRedirect
{
    /// <summary>Why the trip can't take the new goal while moving (for the debug log), or null when it can.</summary>
    public static string? WhyNot(RedirectCheck c)
    {
        if (c.TripZone != c.Here || c.NewZone != c.Here) return "another zone";
        if (!c.OrdinaryLeg) return "not on an ordinary leg (a portal, a giver's dismount, or the trip is over)";
        if (c.PortalAhead) return "the new goal is through a portal";
        if (c.Giver) return "a giver's landing";
        if (c.ModeChanged) return "travelled to otherwise (on foot, no flying or a quest mount)";
        if (!c.Walking) return "not walking or flying in the zone";
        if (c.TransportEvent) return "a transport under way";
        if (c.OwnManoeuvre) return "the trip is busy with a move of its own";
        if (!c.NavMoving) return "the navigation isn't walking or flying along its way";
        return null;
    }
}
