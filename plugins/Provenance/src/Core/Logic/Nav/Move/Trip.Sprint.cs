using System;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Sprint on long walks: the trip presses it once per stretch of walking (the walks and ledges between the start, a link and the
/// end), on foot, when the game says it is ready, no mount is coming for the rest of the way (no flight ahead) and at least
/// <see cref="SprintFrom"/> yalms of the stretch remain, not counting the last <see cref="SprintNotNear"/> of an exact end (a measured
/// standing position: overshooting it fails the walk). Never in a fight (Sprint lasts half as long there for the same minute's recast,
/// and the press would land among the fight's own actions), swimming or busy. Behaviour, not variation: exact mode presses it too. A
/// press the game doesn't take is tried again after <see cref="SprintRetry"/> at most <see cref="SprintPresses"/> times a stretch, so a
/// refusal is never pressed in a loop; once Sprint's status is on, the stretch is done. The time model counts it alike
/// (<see cref="TripTimeModel.SprintSeconds"/>).
/// </summary>
public sealed partial class Trip
{
    /// <summary>Sprint is pressed only with at least this much walking left in the stretch (the owner's rule).</summary>
    public const float SprintFrom = 50f;
    /// <summary>The last this many yalms to an exact end don't count as walking left (the owner's rule).</summary>
    public const float SprintNotNear = 10f;
    /// <summary>A press of Sprint the game didn't take is tried again after this long, at most <see cref="SprintPresses"/> times a stretch.</summary>
    private const double SprintRetry = 1.5;
    private const int SprintPresses = 2;

    /// <summary>The stretch Sprint was last judged for: the plan (<see cref="Ways"/>) and the leg it starts at.</summary>
    private (int Ways, int From) sprintStretch = (-1, -1);
    private int sprintPresses;
    private double sprintPressedAt;
    private bool sprintDone;

    /// <summary>The order for this frame on a walk, with a press of Sprint when it is due (<see cref="Trip"/>'s Sprint rules).</summary>
    private TripOrder WithSprint(TripOrder order, TripSense s, PathFollower f)
    {
        if (order.Press != TripPress.None || Phase != TripPhase.Walk) return order;
        var from = leg;
        while (from > 0 && legs[from - 1].Kind is LegKind.Walk or LegKind.Crossing) from--;
        if (sprintStretch != (Ways, from))
        {
            sprintStretch = (Ways, from);
            sprintPresses = 0;
            sprintDone = false;
        }
        if (s.Sprinting) sprintDone = true;
        if (sprintDone || sprintPresses >= SprintPresses || sprintPresses > 0 && s.Time - sprintPressedAt < SprintRetry) return order;
        if (!s.SprintReady || s.Mounted || s.Flying || s.Diving || s.Swimming || s.InCombat || s.Occupied) return order;
        if (WalkingLeft(f, s) < SprintFrom) return order;
        sprintPresses++;
        sprintPressedAt = s.Time;
        return order with { Press = TripPress.Sprint };
    }

    /// <summary>
    /// The walking left in the stretch from here, as Sprint counts it: none when a flight lies ahead (the mount is coming), and an exact
    /// end's last <see cref="SprintNotNear"/> yalms left out.
    /// </summary>
    private float WalkingLeft(PathFollower f, TripSense s)
    {
        for (var i = leg; i < legs.Count; i++)
            if (legs[i].Kind == LegKind.Fly) return 0;
        var left = f.Remaining(s.Position);
        var next = leg + 1;
        for (; next < legs.Count && legs[next].Kind is LegKind.Walk or LegKind.Crossing; next++) left += legs[next].Length;
        if (next == legs.Count && request.PreciseEnd) left -= SprintNotNear;
        return MathF.Max(0, left);
    }
}
