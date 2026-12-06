namespace Provenance.Core.Logic.Run;

/// <summary>What Travel does after Provenance's own navigation ended a walk without arriving.</summary>
internal enum NavEndStep { StoppedByPlayer, AskAgain, Unstick, TeleportAndAskAgain, GiveUp }

/// <summary>
/// The navigator's reason decides. A passing one (the map still being built, a zone change) is asked again. A stop on the way
/// (the character got stuck while moving) gets the usual unsticking: another way, a jump and a step back, a side-step, the
/// zone's aetheryte. A map answer is different: the planner looked at the map and found no way to the goal, and asking again
/// from a few yalms away gets the same answer, so jumping and side-stepping only walk the character to and fro (0.37.0
/// report, Mists biast). Such a trip starts over from the zone's aetheryte once, where a new start can change the way, or
/// gives up at once when its caller has other places to go to (a hunt's next spawn area). Once the unsticking has begun (the
/// character got stuck on the way), it goes on as it always did, whatever the next plan says.
/// </summary>
internal static class NavEndRule
{
    public static NavEndStep After(bool byPlayer, bool retryable, bool mapAnswer, bool giveUpOnMapAnswer, bool canTeleport, bool unsticking = false)
    {
        if (byPlayer) return NavEndStep.StoppedByPlayer;
        if (retryable) return NavEndStep.AskAgain;
        if (!mapAnswer || unsticking) return NavEndStep.Unstick;
        return !giveUpOnMapAnswer && canTeleport ? NavEndStep.TeleportAndAskAgain : NavEndStep.GiveUp;
    }
}
