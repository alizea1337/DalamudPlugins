using System;

namespace Provenance.Modules.GrandCompany.Logic;

internal enum CompanyDeadline { Continue, PreparationTimeout, CombatTimeout }
internal enum CompanyHuntAction { Wait, Pause, VisitOfficer, Continue }

internal static class CompanyHunt
{
    // Once the last drop arrives the hunter owns the deadline, including during a pending pause or replan.
    public static CompanyDeadline Deadline(bool postDrop, bool combatExpired, DateTime now, DateTime prepareBy)
    {
        if (combatExpired) return CompanyDeadline.CombatTimeout;
        return !postDrop && now >= prepareBy ? CompanyDeadline.PreparationTimeout : CompanyDeadline.Continue;
    }

    public static CompanyHuntAction AfterTick(bool finished, bool paused, bool pauseRequested, bool returningToOfficer)
    {
        if (!finished && !paused) return CompanyHuntAction.Wait;
        if (pauseRequested) return CompanyHuntAction.Pause;
        return returningToOfficer ? CompanyHuntAction.VisitOfficer : CompanyHuntAction.Continue;
    }
}
