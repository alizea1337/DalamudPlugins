namespace Provenance.Core.Logic.Run;

/// <summary>What a trip to an NPC or an object does once it is within the trip's own reach of it.</summary>
public enum ReachStep
{
    /// <summary>Arrived: stop here.</summary>
    Stop,
    /// <summary>Not yet: the walk goes on (or is asked for, when none was).</summary>
    WalkOn,
    /// <summary>The walk ended short of where the game lets the character talk: walk as near as the ground reaches, once.</summary>
    CloseIn,
}

/// <summary>
/// Arriving at an NPC or an object to talk to: the trip stops once the game's own check says the character can
/// interact from where it stands, or once the way can't bring it any nearer. Without the check (null) the trip's
/// own reach is all there is to go by.
/// </summary>
public static class TalkArrival
{
    /// <param name="inReach">The game's interaction check from here; null when it can't be asked.</param>
    /// <param name="walked">A walk was asked for on this trip.</param>
    /// <param name="walkingOn">That walk is still running.</param>
    /// <param name="closedIn">The walk as near as the ground reaches was asked for already.</param>
    public static ReachStep Next(bool? inReach, bool walked, bool walkingOn, bool closedIn)
    {
        if (inReach != false) return ReachStep.Stop;
        if (!walked || walkingOn) return ReachStep.WalkOn;
        return closedIn ? ReachStep.Stop : ReachStep.CloseIn;
    }
}
