using System;
using Provenance.Core.Logic.Nav.Ground;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

public sealed partial class Trip
{
    private bool walkingThroughDoor;
    internal uint? WaitingDoor => Phase == TripPhase.Door ? legs[leg].Crossing?.Id : null;

    private TripOrder ThroughDoor(TripSense s)
    {
        Hold(s.Time);
        var door = legs[leg].Crossing!.Value;
        if (s.Time - phaseSince >= 8)
            return MissedCrossing(door, s.Time, L("The plot gate did not let the character through."), observed: false);
        if (s.DoorOpen != true || s.Occupied) return TripOrder.Still();
        GateOpen(s.Time);
        if (Across(s.Position, door.To) <= 0.6f && MathF.Abs(s.Position.Y - door.To.Y) <= GroundSettings.Game.AgentClimb)
        {
            ThroughGate();
            NextLeg(s.Time);
            return TripOrder.Still();
        }
        walkingThroughDoor = true;
        return new TripOrder(true, Heading.Of(door.To - s.Position), 0, TripPress.None, false);
    }
}
