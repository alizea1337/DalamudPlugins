using System;
using System.Text;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>The first six seconds of take-off and flight, at four samples a second plus the first launch events. A report copied immediately can read
/// the samples already gathered without ending the recording; the full trace is still written to the log on completion.</summary>
internal sealed class TakeOffTrace
{
    private const string Label = "take-off trace (time, phase, place, facing, move state -> order)";
    private const double Duration = 6, Every = 0.25;
    private readonly StringBuilder samples = new();
    private double from = -1, next;
    private Launch seen, previous;
    private const int MaxRetries = 8;
    private int retries;

    [Flags]
    private enum Launch
    {
        None = 0, Control = 1, Jump = 2, FollowUp = 4, Flying = 8, Lift = 16,
        GroundCreep = 32, GroundMove = 64, AirCreep = 128, AirMove = 256,
    }

    // Both jump orders can fall between two samples. Keep first occurrences and a bounded number
    // of fresh attempts after release. Alternating creep and full speed is one continuous push.
    private static Launch Events(TripSense sense, DriverOrder order)
    {
        var events = sense.ManualTakeOff.HasValue ? Launch.Control : Launch.None;
        if (order.Press == TripPress.Jump)
            events |= sense.MoveState is 3 or 4 ? Launch.FollowUp : Launch.Jump;
        if (sense.Flying) events |= Launch.Flying;
        if (!order.Move) return events;
        if (order.Lift) return events | Launch.Lift;
        if (order.Creep) return events | (sense.Flying ? Launch.AirCreep : Launch.GroundCreep);
        return events | (sense.Flying ? Launch.AirMove : Launch.GroundMove);
    }

    public string? Pending => from >= 0 && samples.Length > 0 ? Label + " (pending):" + samples : null;

    public string? Sample(TripPhase? phase, TripSense sense, DriverOrder order)
    {
        if (from < 0)
        {
            if (phase != TripPhase.TakeOff) return null;
            from = next = sense.Time;
            seen = previous = Launch.None;
            retries = 0;
            samples.Clear();
        }
        if (phase != null && sense.Time - from <= Duration)
        {
            var events = Events(sense, order);
            const Launch push = Launch.GroundMove | Launch.GroundCreep | Launch.AirMove | Launch.AirCreep;
            var started = events & ~previous;
            if ((previous & push) != 0) started &= ~push;
            previous = events;
            if (sense.Time >= next) next = sense.Time + Every;
            else if ((events & ~seen) == 0)
            {
                if (started == Launch.None || retries >= MaxRetries) return null;
                retries++;
            }
            seen |= events;
            var at = sense.Position;
            var input = order.Creep ? "creep" : !order.Move ? "hold" : order.Lift ? "lift" : "go";
            var control = sense.ManualTakeOff switch { true => " manual", false => " auto", _ => "" };
            var press = order.Press != TripPress.None ? " " + order.Press : "";
            samples.Append(FormattableString.Invariant(
                $" | {sense.Time - from:0.00} {phase} ({at.X:0.0} {at.Y:0.0} {at.Z:0.0}) f{sense.Facing:0.00} m{sense.MoveState}{(sense.Flying ? " fly" : "")}{control} -> {input} h{order.Heading:0.00} p{order.Pitch:0.00}{press}"));
            return null;
        }
        var line = Label + ":" + samples;
        from = -1;
        samples.Clear();
        return line;
    }
}
