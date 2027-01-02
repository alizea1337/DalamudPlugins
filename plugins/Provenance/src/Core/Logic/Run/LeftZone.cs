using System.Numerics;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Core.Logic.Run;

/// <summary>What a trip does once the character stands in another zone than the one it was walking or flying in.</summary>
/// <remarks>
/// <see cref="TeleportBack"/>: by teleport into the zone and on from its aetheryte. <see cref="GiveUp"/>: the way there leads out of the
/// zone. <see cref="Stop"/>: what is under way stops, as when the player moves the character.
/// </remarks>
internal enum LeftZoneStep { TeleportBack, GiveUp, Stop }

/// <summary>
/// Only a zone line the trip itself ran over is put right with a teleport, which costs gil. Whatever else took the character away (the
/// player's own teleport, a summons, another plugin) meant it to be there: going back would undo it, and pay for it. Not a knock-out's way
/// home, nor a duty: the run goes on after those by itself.
/// </summary>
internal static class LeftZone
{
    /// <param name="at">Where the character came out in the zone it entered.</param>
    /// <param name="canTeleport">The trip may still start over from the zone's aetheryte.</param>
    /// <param name="homeOrDuty">A knock-out sent the character home (<see cref="AreaLoads.AfterKnockOut"/>), or it is in a duty.</param>
    public static LeftZoneStep After(ZoneBorders lines, uint left, uint entered, Vector3 at, bool canTeleport, bool homeOrDuty)
        => !homeOrDuty && !lines.Crossed(left, entered, at) ? LeftZoneStep.Stop : canTeleport ? LeftZoneStep.TeleportBack : LeftZoneStep.GiveUp;
}
