using System.Numerics;

namespace Provenance.Core.Logic.Run;

/// <summary>What Travel does before asking for the same walk again (<see cref="StandstillWalks"/>).</summary>
public enum StandstillStep
{
    /// <summary>Ask for it: the last walks got somewhere, or not enough of them ended where they started yet.</summary>
    Walk,
    /// <summary>There: the character stands within the trip's range plus the navigator's stopping margin; the interaction decides.</summary>
    Arrive,
    /// <summary>Stuck where it stands, out of reach: the usual recoveries, not the same walk again.</summary>
    Stuck,
}

/// <summary>
/// Walks Travel asks for again and again that end where they started: the navigator says it arrived (its way ends at the ground
/// nearest the goal, and it stops within half a yalm of that end) while Travel's own arrival rule says not yet. 0.36.1 report:
/// Foundation's aetheryte, range 6; the map's ground ends 6.5 yalms from the crystal, the character stopped 6.15 across, and a walk
/// of 0 yalms was asked for every 0.3 s for 16 s until the watch for paths that get nowhere stepped in. After <see cref="Most"/>
/// such walks Travel decides instead of asking again. Walks that ended with a failure (a map still being checked) don't count: the
/// watch for paths that get nowhere bounds those.
/// </summary>
public sealed class StandstillWalks
{
    /// <summary>Walks asked for again from where the last one started, after it arrived, before Travel decides.</summary>
    public const int Most = 2;
    /// <summary>Within this of where the last walk started, the character hasn't moved (yalms).</summary>
    public const float Still = 0.3f;
    /// <summary>
    /// The navigator ends a trip within half a yalm of its way's end (Trip.EndArrive): a way that ends just inside the range can
    /// leave the character this far outside it (yalms).
    /// </summary>
    public const float StopMargin = 0.5f;
    /// <summary>A destination within this of the last one is the same walk (yalms).</summary>
    private const float SameGoal = 1f;

    private Vector3? from, to;
    private int count;

    /// <summary>A walk to <paramref name="dest"/> was asked for with the character at <paramref name="me"/>.</summary>
    /// <param name="endedArrived">The walk before it ended by arriving, not with a failure.</param>
    public void Issued(Vector3 me, Vector3 dest, bool endedArrived)
    {
        count = endedArrived && Same(me, dest) ? count + 1 : 0;
        from = me;
        to = dest;
    }

    /// <summary>A new trip, or a recovery that moves the character: the count starts afresh.</summary>
    public void Reset()
    {
        from = to = null;
        count = 0;
    }

    /// <summary>Before asking for the walk to <paramref name="dest"/> again, with the trip's target and its arrival rule.</summary>
    public StandstillStep Next(Vector3 me, Vector3 dest, Vector3 target, float range, float? maxRise)
    {
        if (count < Most || !Same(me, dest)) return StandstillStep.Walk;
        return TravelLeg.InArrivalRange(me, target, range + StopMargin, maxRise) ? StandstillStep.Arrive : StandstillStep.Stuck;
    }

    private bool Same(Vector3 me, Vector3 dest)
        => from is { } f && to is { } t && Vector3.Distance(f, me) <= Still && Vector3.Distance(t, dest) <= SameGoal;
}
