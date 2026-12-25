using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Logic.Run;

/// <summary>What Travel does after Provenance's own navigation ended a walk without arriving.</summary>
/// <remarks>
/// <see cref="UnstickPastNewWay"/>: the unsticking, starting past its first step (another way), which the trip already took or which leads back over an edge.
/// <see cref="GiveUpForNow"/>: given up for a reason that passes.
/// </remarks>
internal enum NavEndStep { StoppedByPlayer, AskAgain, Unstick, UnstickPastNewWay, TeleportAndAskAgain, AskWithoutHeight, OtherLaunch, LandNearby, GiveUp, GiveUpForNow }

/// <summary>
/// The navigator's reason decides. A passing one (the map still being built, a zone change) is asked again. A stop on the way
/// (the character got stuck while moving) gets the usual unsticking: another way, a jump and a step back, a side-step, the
/// zone's aetheryte. A map answer is different: the planner looked at the map and found no way to the goal, and asking again
/// from a few yalms away gets the same answer, so jumping and side-stepping only walk the character to and fro (0.37.0
/// report, Mists biast). Such a trip starts over from the zone's aetheryte once, where a new start can change the way, or
/// gives up at once when its caller has other places to go to (a hunt's next spawn area). Once the unsticking has begun (the
/// character got stuck on the way), a subsequent map answer continues the recovery. Where only a link leads away (a Sahagin
/// ship), one that failed starts over from the aetheryte too, also once the unsticking has begun. Other terminal failures stop at once.
/// A trip whose own guard already stepped aside and worked out a new way before it stopped skips the unsticking's first step (another way): it would only ask
/// the same again (6 Dec 2026 log, Limsa's aethernet: the whole ladder seven times). So does one that stopped at an edge, stepped aside or not.
/// A bare spot another plugin named, off the ground in a trip that can't fly, is given up at once: no start gets there.
/// A map answer about a height that may be wrong is asked again without that height before anything else: it costs nothing.
/// </summary>
internal static class NavEndRule
{
    /// <param name="bareSpotOnFoot">The goal is a bare spot (<c>Travel.BareSpot</c>) and the trip can't fly.</param>
    /// <param name="heightInDoubt">The trip asked with a height that may be wrong (<see cref="SpotHeight.InDoubt"/>).</param>
    /// <param name="onlyByLink">Only a link leads away from where the trip started (<c>Travel.LeaveByLink</c>).</param>
    /// <param name="teleportHeld">Only the game's ticket question about another teleport keeps the trip from starting over from the zone's aetheryte.</param>
    public static NavEndStep After(NavFailure failure, bool giveUpOnMapAnswer, bool canTeleport, bool unsticking, bool triedLaunch,
        bool bareSpotOnFoot = false, bool heightInDoubt = false, bool teleportHeld = false, bool onlyByLink = false)
    {
        if (!failure.ByPlayer && !failure.Retryable)
        {
            if (OutOfReach(failure, bareSpotOnFoot)) return NavEndStep.GiveUp;
            if (failure.TakeOffRefused) return triedLaunch ? NavEndStep.GiveUp : NavEndStep.OtherLaunch;
            if (failure.LandingRefused) return NavEndStep.LandNearby;
            if (failure.MapAnswer && heightInDoubt) return NavEndStep.AskWithoutHeight;
            // The link failed, and there is no other way off: the same as a map answer.
            if (onlyByLink && failure.LinkFailed) return canTeleport ? NavEndStep.TeleportAndAskAgain : teleportHeld ? NavEndStep.GiveUpForNow : NavEndStep.GiveUp;
        }
        return After(failure.ByPlayer, failure.Retryable, failure.MapAnswer, giveUpOnMapAnswer, canTeleport,
            unsticking, failure.SteppedAside || failure.AtAnEdge, failure.NoHeadway, teleportHeld);
    }

    /// <summary>A bare spot with no ground near it, on foot: a teleport to the zone's aetheryte would only be paid for the same answer.</summary>
    public static bool OutOfReach(NavFailure failure, bool bareSpotOnFoot) => bareSpotOnFoot && failure.GoalOffGround;

    /// <summary>The trip ended for a reason that a start from the zone's aetheryte is meant for: given up all the same, its price may be why.</summary>
    /// <param name="onlyByLink">Only a link leads away from where the trip started (<c>Travel.LeaveByLink</c>).</param>
    public static bool WouldStartOver(NavFailure failure, bool bareSpotOnFoot, bool onlyByLink)
        => (failure.MapAnswer || onlyByLink && failure.LinkFailed) && !OutOfReach(failure, bareSpotOnFoot);

    /// <param name="steppedAside">The trip stepped aside and planned again on its own before it stopped (<see cref="Nav.Move.NavFailure.SteppedAside"/>).</param>
    public static NavEndStep After(bool byPlayer, bool retryable, bool mapAnswer, bool giveUpOnMapAnswer, bool canTeleport, bool unsticking = false,
        bool steppedAside = false, bool noHeadway = false, bool teleportHeld = false)
    {
        if (byPlayer) return NavEndStep.StoppedByPlayer;
        if (retryable) return NavEndStep.AskAgain;
        if (!mapAnswer && !noHeadway) return NavEndStep.GiveUp;
        if (unsticking) return NavEndStep.Unstick;
        if (!mapAnswer) return steppedAside ? NavEndStep.UnstickPastNewWay : NavEndStep.Unstick;
        if (giveUpOnMapAnswer) return NavEndStep.GiveUp;
        return canTeleport ? NavEndStep.TeleportAndAskAgain : teleportHeld ? NavEndStep.GiveUpForNow : NavEndStep.GiveUp;
    }
}
