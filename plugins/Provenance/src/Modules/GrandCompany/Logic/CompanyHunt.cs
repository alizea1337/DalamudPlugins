using System;
using Provenance.Core.Logic.Combat;

namespace Provenance.Modules.GrandCompany.Logic;

internal enum CompanyDeadline { Continue, PreparationTimeout, CombatTimeout, DefenceTimeout }
internal enum CompanyHuntAction { Wait, Pause, VisitOfficer, Continue }

internal static class CompanyHunt
{
    // Once the last drop arrives the hunter owns the deadline, including during a pending pause or replan.
    // Before it, a fight against an attacker outlives the deadline by at most the hunter's limit on one fight: replanning mid-fight
    // would start a trip, a job change or a sale in combat, and a fight that long is one the hunter could not win.
    public static CompanyDeadline Deadline(bool postDrop, bool combatExpired, DateTime now, DateTime prepareBy, bool defending = false)
    {
        if (combatExpired) return CompanyDeadline.CombatTimeout;
        if (postDrop || now < prepareBy) return CompanyDeadline.Continue;
        if (!defending) return CompanyDeadline.PreparationTimeout;
        return now - prepareBy >= HuntEngagement.Limit ? CompanyDeadline.DefenceTimeout : CompanyDeadline.Continue;
    }

    // Past the deadline the preparation was only waiting out a fight, so a stop beside a monster still attacking is no plain pause.
    // Before it, the pause is the player's own: they asked for it and are there to see it, so it stays one they can resume.
    public static bool PauseNeedsReview(bool pausedUnderAttack, DateTime now, DateTime prepareBy)
        => pausedUnderAttack && now >= prepareBy;

    public static CompanyHuntAction AfterTick(bool finished, bool paused, bool pauseRequested, bool returningToOfficer)
    {
        if (!finished && !paused) return CompanyHuntAction.Wait;
        if (pauseRequested) return CompanyHuntAction.Pause;
        return returningToOfficer ? CompanyHuntAction.VisitOfficer : CompanyHuntAction.Continue;
    }
}
