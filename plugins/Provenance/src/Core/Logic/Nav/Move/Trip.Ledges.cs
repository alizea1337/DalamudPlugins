using System;
using System.Collections.Generic;
using System.Numerics;
using static Provenance.Core.Logic.Text.Loc;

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
    /// <summary>From standing the full pace is reached within this long (seconds; <see cref="MovementModel.StartRamp"/>).</summary>
    private const double SpeedUp = 0.2;
    /// <summary>A walk-off not down on its floor within this long (seconds) is counted missed.</summary>
    private const double WalkOffLimit = 2;
    /// <summary>A walk-off has left its edge once this far past it across (yalms).</summary>
    private const float PastTheEdge = 0.5f;

    /// <summary>The walk's own pace fades over this long (seconds) while the character goes the way it is sent, only slower.</summary>
    private const float WalkPaceFades = 3f;

    private readonly Queue<(double At, Vector3 Where)> paceFrames = new();
    private (double At, Vector3 Where) paceLast;
    private Vector3 lastStride;
    private (bool Mounted, bool Sprinting, bool Jogging, bool Swimming) paceKind;
    /// <summary>
    /// The walk's own pace of late (yalms a second), kept through turns, pauses, steps aside and new ways, and while something pushes the
    /// character aside (a stride off the way is never taken for it); 0 until it has been measured, and again after mounting, dismounting,
    /// Sprint, Jog, a swim, a flight or a ride along a link.
    /// </summary>
    private float walkPace;
    /// <summary>The speeds the way was worked out with.</summary>
    private TripTimeModel planned = new();

    /// <summary>The walk's own pace, and until that is measured the speed known for it: a trip can begin inside a push.</summary>
    private float OwnPace(TripSense s) => walkPace > 0 ? walkPace : s.Mounted ? planned.RideSpeed
        : s.Sprinting ? planned.SprintSpeed : s.Jogging ? planned.JogSpeed : planned.RunSpeed;
    /// <summary>The ledge taken and not yet come out (null: none).</summary>
    private LedgeTaken? ledgeTaken;
    /// <summary>The walk leg (plan, leg) whose walk-off has been taken already.</summary>
    private (int Ways, int Leg) walkOffTaken = (-1, -1);
    /// <summary>The ledge lines not yet taken, oldest first (two ledges may come out between two looks).</summary>
    private readonly Queue<string> ledgeLines = new();

    private sealed record LedgeTaken(string What, Vector3 From, Vector3 To, bool Jog, bool Sprint, float Pace, double At, bool WalkOff)
    {
        public string After { get; init; } = "";
    }

    /// <summary>Every frame on the ground: kept for the pace before a ledge and the walk's own.</summary>
    private void WatchPace(TripSense s, Vector3 stride)
    {
        lastStride = stride;
        if (paceKind != (s.Mounted, s.Sprinting, s.Jogging, s.Swimming))
        {
            paceKind = (s.Mounted, s.Sprinting, s.Jogging, s.Swimming);
            paceFrames.Clear();
            walkPace = 0;
        }
        // Carried along by a lift or a pad, it isn't the walk's pace either, nor were the last frames before it was seen to board.
        if (s.Flying || s.Diving || Phase == TripPhase.Link)
        {
            paceFrames.Clear();
            walkPace = 0;
            beenOnTheMap = fromAnEdge = false;
            return;
        }
        var walking = s.MoveState == 0 && OffTheOrder(stride) < PushedAside;
        if (walking) walkPace *= MathF.Exp(-(float)Math.Max(0, s.Time - paceLast.At) / WalkPaceFades);
        paceFrames.Enqueue((s.Time, s.Position));
        paceLast = (s.Time, s.Position);
        while (paceFrames.Count > 1 && s.Time - paceFrames.Peek().At > PaceWindow) paceFrames.Dequeue();
        // Not while it is still getting up to speed: that pace would hide a push right after it set off. Faster than anyone walks or rides is a hitch, or a pad.
        if (walking && s.Time - sent!.Value.Since >= PaceWindow + SpeedUp && Pace() is var pace && pace > walkPace
            && pace <= SpeedBook.Band(s.Mounted ? SpeedKind.Ride : SpeedKind.Jog).High) walkPace = pace;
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
        terms = LedgeTerms.Of(s);
        ledgeTaken = new LedgeTaken(what, from, to, s.Jogging, s.Sprinting, Pace(), s.Time, walkOff);
    }

    /// <summary>How the ledge taken came out: its line for the debug log (<see cref="TakeLedgeLine"/>). Nothing when none is pending.</summary>
    private void LedgeOutcome(string outcome)
    {
        if (ledgeTaken is not { } l) return;
        var pace = float.IsNaN(l.Pace) ? "pace not measured" : FormattableString.Invariant($"{l.Pace:0.0} y/s across before it");
        ledgeLines.Enqueue($"{l.What} from {NavText.Where(l.From)} to {NavText.Where(l.To)}: Jog {(l.Jog ? "on" : "off")}, Sprint {(l.Sprint ? "on" : "off")}, {pace}; {outcome}{l.After}");
        ledgeTaken = null;
    }

    private bool ApproachingWalkOff => Phase == TripPhase.Walk && legs[leg].Drop >= 0 && walkOffTaken != (Ways, leg);

    /// <summary>The character was seen in the air since it passed the walk-off's edge.</summary>
    private bool fellFromEdge;
    /// <summary>Where it was last on its feet at the edge, and the stride it went over with: nothing steers the fall.</summary>
    private Vector3 overFrom, overAlong;

    /// <summary>
    /// Track the walk past its edge. True if the walker must stop: the rest of its way is void, and a new one is worked out from the
    /// ground (or the trip has ended). A landing counts only on the way itself: another floor of about the planned one's height is a miss.
    /// </summary>
    private bool WatchWalkOff(TripSense s, PathFollower f)
    {
        var here = legs[leg];
        if (here is not { Kind: LegKind.Walk, Drop: >= 0 } || here.Drop + 1 >= here.Points.Count) return false;
        if (s.Swimming || s.Diving) s = s with { MoveState = 0 };
        var edge = here.Points[here.Drop];
        var below = here.Points[here.Drop + 1];
        if (walkOffTaken != (Ways, leg) && f.Next > here.Drop && Across(s.Position, edge) >= PastTheEdge * 0.2f
            && Vector3.Dot(new Vector3(s.Position.X - edge.X, 0, s.Position.Z - edge.Z), new Vector3(below.X - edge.X, 0, below.Z - edge.Z)) > 0)
        {
            walkOffTaken = (Ways, leg);
            fellFromEdge = false;
            overAlong = Flat(below - edge);
            TookLedge("walk-off", edge, below, s, walkOff: true);
        }
        if (ledgeTaken is not { WalkOff: true } taken) return false;
        fellFromEdge |= s.MoveState is >= 2 and <= 5;
        if (!fellFromEdge)
        {
            overFrom = s.Position;
            if (lastStride.LengthSquared() > 1e-4f) overAlong = lastStride;
        }
        if (s.MoveState == 0 && Across(s.Position, taken.From) >= PastTheEdge && OnTheWayBelow(s.Position, here))
        {
            LedgeOutcome("landed on the planned floor");
            return ReplanFromLedge(s.Time);
        }
        // Down where the whole trip was to end, whatever the way to it: arrived.
        if (StandsAtTheEnd(s, f)) return false;
        if (s.MoveState == 0 && fellFromEdge && CarriedOn(s, taken, below))
        {
            LedgeOutcome(FormattableString.Invariant($"landed on the planned floor, carried on {Across(s.Position, taken.From):0.0} yalms from its edge"));
            if (ReplanFromLedge(s.Time)) return true;
            // The foot of the edge lies behind it now.
            if (f.Next == here.Drop + 1 && f.Next + 1 < here.Points.Count && groundTo!(s.Position, here.Points[f.Next + 1])) f.PassCorner();
            else if (f.Next == here.Drop + 1 || !groundTo!(s.Position, f.Target))
            {
                // Nothing went wrong: only the way on doesn't begin here.
                Enter(TripPhase.Replanning, s.Time);
                return true;
            }
            return false;
        }
        // (A step of the rock on the way down is no landing yet: it goes on over it, until the time is up.)
        var elsewhere = s.MoveState == 0 && fellFromEdge && s.Position.Y < taken.From.Y - LandingLevel && !OnTheWayBelow(s.Position, here, stepAbove: true);
        // Fallen below everything the way leads to: nothing to push on for. Counted once it is down, or out of time.
        if (s.MoveState != 0 && s.Time - taken.At <= WalkOffLimit)
        {
            var lowest = below.Y;
            for (var i = here.Drop + 2; i < here.Points.Count; i++) lowest = MathF.Min(lowest, here.Points[i].Y);
            if (s.Position.Y < lowest - LandingLevel) return true;
        }
        if (!elsewhere && s.Time - taken.At <= WalkOffLimit) return false;
        LeaveOut("walk-off", null, taken.From, observed: fellFromEdge || !s.Busy);
        LedgeOutcome(elsewhere ? $"missed: came down beside the planned way (at {NavText.Where(s.Position)})"
            : FormattableString.Invariant($"missed: not down on the planned floor after {WalkOffLimit:0} s (at {NavText.Where(s.Position)})"));
        var why = fellFromEdge ? L($"Came down away from the landing spot at {NavText.Where(taken.To)}.") : L("The character did not leave the ledge.");
        Note = why;
        // Held up at the edge by a window, it never went over: nothing was missed.
        Misses.Miss(seen: fellFromEdge || !s.Busy);
        Misses.Recovering = true;
        if (Misses.TooMany)
        {
            FailAfterMisses(why);
            return true;
        }
        // Worked out from firm ground: still falling, it waits for its feet first (bounded by FeetLimit).
        awaitFeet = recovering = true;
        return ReplanFromLedge(s.Time);
    }

    /// <summary>
    /// Down on the walk-off's lower floor, level with it, as far on as the speed at the edge and the depth of the fall carried it straight ahead
    /// (a mount goes some five yalms past an edge two yalms high, whatever way the route turns below it), on ground the map joins straight to
    /// the foot of the edge. Without the map to ask, no.
    /// </summary>
    private bool CarriedOn(TripSense s, LedgeTaken taken, Vector3 below)
    {
        if (groundTo == null || overAlong.LengthSquared() < 1e-6f || MathF.Abs(s.Position.Y - below.Y) > LandingLevel) return false;
        var speed = float.IsNaN(taken.Pace) ? OwnPace(s) : taken.Pace;
        var reach = MovementModel.Measured.CarriedPast(speed, taken.From.Y - below.Y);
        var ahead = Vector3.Normalize(overAlong);
        var on = overFrom + ahead * Math.Clamp(Vector3.Dot(Flat(s.Position - overFrom), ahead), 0, reach);
        return Across(s.Position, on) <= LandingRadius && groundTo(below, s.Position);
    }

    /// <summary>A landing within this of its way is on it, without asking the map (which keeps this far off walls and edges).</summary>
    private const float OnTheWay = 0.5f;

    /// <summary>
    /// Whether the character stands on the walk-off's lower floor by its way: within <see cref="LandingRadius"/> of the way from the foot
    /// of the edge on (carried on past the first corner along the way is fine), level with it there, and, further off than
    /// <see cref="OnTheWay"/>, on ground the map joins straight to it. <paramref name="stepAbove"/>: whether it stands over the way
    /// instead, higher than its floor.
    /// </summary>
    private bool OnTheWayBelow(Vector3 at, TripLeg walk, bool stepAbove = false)
    {
        var below = walk.Points[walk.Drop + 1];
        var from = walk.Points[walk.Drop] with { Y = below.Y };
        for (var i = walk.Drop + 1; i < walk.Points.Count; from = walk.Points[i++])
        {
            var piece = walk.Points[i] - from;
            var length = Flat(piece).LengthSquared();
            var on = from + piece * (length < 1e-6f ? 0 : Math.Clamp(Vector3.Dot(Flat(at - from), Flat(piece)) / length, 0, 1));
            var beside = Across(at, on);
            if (beside > LandingRadius) continue;
            if (stepAbove)
            {
                if (at.Y > on.Y + LandingLevel) return true;
                continue;
            }
            if (MathF.Abs(at.Y - on.Y) > LandingLevel) continue;
            if (beside <= OnTheWay || groundTo == null || groundTo(on, at) || groundTo(below, at)) return true;
        }
        return false;
    }

    /// <summary>On its feet at the end of the trip's last leg (or in reach of the goal itself).</summary>
    private bool StandsAtTheEnd(TripSense s, PathFollower f)
        => s.MoveState == 0 && leg == legs.Count - 1
           && (AtTheGoal(f, s.Position) || Across(s.Position, f.End) <= f.Arrive && MathF.Abs(s.Position.Y - f.End.Y) <= LandingLevel);

    /// <summary>The oldest ledge line not yet said, once; null when none is left.</summary>
    public string? TakeLedgeLine() => ledgeLines.Count > 0 ? ledgeLines.Dequeue() : null;
}
