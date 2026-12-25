using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Sprint on long walks: the trip presses it once per stretch of walking (the walks and ledges between the start, a link and the
/// end), on foot, when the game says it is ready, no mount is coming for the rest of the way (no flight ahead, no ride straight after
/// the walk: <see cref="TripRequest.RideFollows"/>) and at least <see cref="SprintFrom"/> yalms of the stretch remain. A stretch that
/// ends hard, at a jump or a drop (their arcs are checked at running speed: sprinting, the character lands about a third further)
/// or at an exact end (a measured standing position: overshooting it fails the walk, and its last <see cref="SprintNotNear"/> yalms
/// don't count), is sprinted only when Sprint runs out before it: with at least <see cref="SprintReach"/> of walking left. Never in a
/// fight (Sprint lasts half as long there for the same minute's recast, and the press would land among the fight's own actions),
/// swimming or busy. Behaviour, not variation: exact mode presses it too. A press the game doesn't take is tried again after
/// <see cref="SprintRetry"/> at most <see cref="SprintPresses"/> times a stretch, so a refusal is never pressed in a loop; once
/// Sprint's status is on, the stretch is done. The time model counts it alike (<see cref="TripTimeModel.SprintSeconds"/>).
/// </summary>
public sealed partial class Trip
{
    /// <summary>Sprint is pressed only with at least this much walking left in the stretch (the owner's rule).</summary>
    public const float SprintFrom = 50f;
    /// <summary>The last this many yalms to an exact end don't count as walking left (the owner's rule).</summary>
    public const float SprintNotNear = 10f;
    /// <summary>
    /// How far a press of Sprint carries: its time outside a fight at its speed (20 s at 7.8 y/s, 156 yalms). A stretch that ends
    /// hard needs this much walking left, so Sprint has run out before its end.
    /// </summary>
    public const float SprintReach = TripTimeModel.SprintDuration * TripTimeModel.StartingSprintSpeed;
    /// <summary>A press of Sprint the game didn't take is tried again after this long, at most <see cref="SprintPresses"/> times a stretch.</summary>
    private const double SprintRetry = 1.5;
    private const int SprintPresses = 2;

    /// <summary>The stretch Sprint was last judged for: the plan (<see cref="Ways"/>) and the leg it starts at.</summary>
    private (int Ways, int From) sprintStretch = (-1, -1);
    private int sprintPresses;
    private double sprintPressedAt;
    private bool sprintDone;

    /// <summary>A leg Sprint must have run out before: a jump or a drop, crossed or walked off (the walk's <see cref="TripLeg.Drop"/>).</summary>
    internal static bool EndsSprint(TripLeg leg)
        => leg is { Kind: LegKind.Crossing, Crossing.Kind: LinkKind.Jump or LinkKind.Drop } or { Kind: LegKind.Walk, Drop: >= 0 };

    /// <summary>The order for this frame on a walk, with a press of Sprint when it is due (<see cref="Trip"/>'s Sprint rules).</summary>
    private TripOrder WithSprint(TripOrder order, TripSense s, PathFollower f)
    {
        if (order.Press != TripPress.None || Phase != TripPhase.Walk) return order;
        var from = leg;
        while (from > 0 && legs[from - 1].Kind is LegKind.Walk or LegKind.Crossing && !EndsSprint(legs[from - 1])) from--;
        if (sprintStretch != (Ways, from))
        {
            sprintStretch = (Ways, from);
            sprintPresses = 0;
            sprintDone = false;
        }
        if (s.Sprinting) sprintDone = true;
        if (sprintDone || sprintPresses >= SprintPresses || sprintPresses > 0 && s.Time - sprintPressedAt < SprintRetry) return order;
        if (request.RideFollows || !s.SprintReady || s.Mounted || s.Flying || s.Diving || s.Swimming || s.InCombat || s.Occupied) return order;
        var (left, hard) = WalkingLeft(f, s);
        if (left < (hard ? SprintReach : SprintFrom)) return order;
        sprintPresses++;
        sprintPressedAt = s.Time;
        return order with { Press = TripPress.Sprint };
    }

    /// <summary>
    /// The walking left in the stretch from here, as Sprint counts it, and whether the stretch ends hard (a jump, a drop, an exact end):
    /// none when a flight lies ahead (the mount is coming, unless there is none to be had), and an exact end's last <see cref="SprintNotNear"/> yalms left out.
    /// </summary>
    private (float Yalms, bool Hard) WalkingLeft(PathFollower f, TripSense s)
    {
        for (var i = leg; !mountDeclined && i < legs.Count; i++)
            if (legs[i].Kind == LegKind.Fly) return (0, false);
        var here = legs[leg];
        // A walk-off ahead on this very leg.
        if (here is { Kind: LegKind.Walk, Drop: >= 0 } && f.Next <= here.Drop && here.Drop < f.Points.Count)
            return (Vector3.Distance(s.Position, f.Points[f.Next]) + Along(f.Points, f.Next, here.Drop), true);
        var left = f.Remaining(s.Position);
        var next = leg + 1;
        for (; next < legs.Count && legs[next].Kind is LegKind.Walk or LegKind.Crossing; next++)
        {
            var ahead = legs[next];
            if (ahead.Kind == LegKind.Crossing && EndsSprint(ahead)) return (left, true);
            if (EndsSprint(ahead)) return (left + Along(ahead.Points, 0, ahead.Drop), true);
            left += ahead.Length;
        }
        // Out of a cave without the mount: what follows is planned there, a jump perhaps.
        if (next < legs.Count && legs[next].Kind == LegKind.Fly) return (left, true);
        if (next == legs.Count && request.PreciseEnd) return (MathF.Max(0, left - SprintNotNear), true);
        return (left, false);
    }

    /// <summary>The length along <paramref name="points"/> from one corner to another (0 when the second isn't after the first).</summary>
    internal static float Along(IReadOnlyList<Vector3> points, int from, int to)
    {
        var length = 0f;
        for (var i = from; i < to && i + 1 < points.Count; i++) length += Vector3.Distance(points[i], points[i + 1]);
        return length;
    }
}
