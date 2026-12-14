using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// One debug-log line for every jump, drop and walk-off the trip takes: whether Jog or Sprint was on, the pace across the ground just
/// before it (the press, the step off the lip, the walk past a walk-off's edge), and how it came out: down on the planned floor, missed,
/// or a new way worked out before it came down. Jumps are checked at the running pace only (the owner's decision, December 2026: a check
/// at Jog's pace too would drop most jumps up a face), so the reports show whether Jog makes the character miss.
/// </summary>
public sealed partial class Trip
{
    /// <summary>The pace before a ledge is measured over about this long (seconds): a few frames, not one frame's jitter.</summary>
    private const double PaceWindow = 0.3;
    /// <summary>A walk-off not down on its floor within this long (seconds) is counted missed.</summary>
    private const double WalkOffLimit = 2;
    /// <summary>A walk-off has left its edge once this far past it across (yalms).</summary>
    private const float PastTheEdge = 0.5f;

    private readonly Queue<(double At, Vector3 Where)> paceFrames = new();
    private (double At, Vector3 Where) paceLast;
    /// <summary>The ledge taken and not yet come out (null: none).</summary>
    private LedgeTaken? ledgeTaken;
    /// <summary>The walk leg (plan, leg) whose walk-off has been taken already.</summary>
    private (int Ways, int Leg) walkOffTaken = (-1, -1);
    /// <summary>The ledge lines not yet taken, oldest first (two ledges may come out between two looks).</summary>
    private readonly Queue<string> ledgeLines = new();

    private sealed record LedgeTaken(string What, Vector3 From, Vector3 To, bool Jog, bool Sprint, float Pace, double At, bool WalkOff);

    /// <summary>Every frame on the ground: kept for the pace before a ledge.</summary>
    private void WatchPace(TripSense s)
    {
        if (s.Flying || s.Diving)
        {
            paceFrames.Clear();
            return;
        }
        paceFrames.Enqueue((s.Time, s.Position));
        paceLast = (s.Time, s.Position);
        while (paceFrames.Count > 1 && s.Time - paceFrames.Peek().At > PaceWindow) paceFrames.Dequeue();
    }

    /// <summary>The pace across the ground over the frames kept (yalms a second); NaN when they span too little time.</summary>
    private float Pace()
    {
        if (paceFrames.Count < 2) return float.NaN;
        var (firstAt, first) = paceFrames.Peek();
        var (lastAt, last) = paceLast;
        var seconds = lastAt - firstAt;
        return seconds >= PaceWindow / 3 ? Across(first, last) / (float)seconds : float.NaN;
    }

    /// <summary>A ledge is taken now: a jump pressed, a drop's lip stepped off, a walk-off's edge passed.</summary>
    private void TookLedge(string what, Vector3 from, Vector3 to, TripSense s, bool walkOff = false)
    {
        LedgeOutcome("no outcome seen before the next ledge");
        ledgeTaken = new LedgeTaken(what, from, to, s.Jogging, s.Sprinting, Pace(), s.Time, walkOff);
    }

    /// <summary>How the ledge taken came out: its line for the debug log (<see cref="TakeLedgeLine"/>). Nothing when none is pending.</summary>
    private void LedgeOutcome(string outcome)
    {
        if (ledgeTaken is not { } l) return;
        var pace = float.IsNaN(l.Pace) ? "pace not measured" : FormattableString.Invariant($"{l.Pace:0.0} y/s across before it");
        ledgeLines.Enqueue($"{l.What} from {NavText.Where(l.From)} to {NavText.Where(l.To)}: Jog {(l.Jog ? "on" : "off")}, Sprint {(l.Sprint ? "on" : "off")}, {pace}; {outcome}");
        ledgeTaken = null;
    }

    private bool ApproachingWalkOff => Phase == TripPhase.Walk && legs[leg].Drop >= 0 && walkOffTaken != (Ways, leg);

    /// <summary>Track the walk past its edge. True if the walker must stop for a new plan.</summary>
    private bool WatchWalkOff(TripSense s, PathFollower f)
    {
        var here = legs[leg];
        if (here is not { Kind: LegKind.Walk, Drop: >= 0 } || here.Drop + 1 >= here.Points.Count) return false;
        var edge = here.Points[here.Drop];
        var below = here.Points[here.Drop + 1];
        if (walkOffTaken != (Ways, leg) && f.Next > here.Drop && Across(s.Position, edge) >= PastTheEdge * 0.2f
            && Vector3.Dot(new Vector3(s.Position.X - edge.X, 0, s.Position.Z - edge.Z), new Vector3(below.X - edge.X, 0, below.Z - edge.Z)) > 0)
        {
            walkOffTaken = (Ways, leg);
            TookLedge("walk-off", edge, below, s, walkOff: true);
        }
        if (ledgeTaken is not { WalkOff: true } taken) return false;
        if (s.MoveState == 0 && MathF.Abs(s.Position.Y - taken.To.Y) <= LandingLevel && Across(s.Position, taken.From) >= PastTheEdge)
            LedgeOutcome("landed on the planned floor");
        else if (s.Time - taken.At > WalkOffLimit)
        {
            // End the observation on time, but keep the bounded footing check
            // if the character is still falling, even before a target change.
            awaitFeet = s.MoveState != 0;
            LedgeOutcome(FormattableString.Invariant($"missed: not down on the planned floor after {WalkOffLimit:0} s (at {NavText.Where(s.Position)})"));
        }
        else return false;
        return ReplanFromLedge(s.Time);
    }

    /// <summary>The oldest ledge line not yet said, once; null when none is left.</summary>
    public string? TakeLedgeLine() => ledgeLines.Count > 0 ? ledgeLines.Dequeue() : null;
}
