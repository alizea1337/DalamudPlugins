using System;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>AgentWKSAnnounce's two gauges and its high-word/low-word job masks for sites one and two.</summary>
internal readonly record struct CriticalDemand(int State, long Ends, uint Jobs, uint First, uint FirstRequired, uint Second, uint SecondRequired)
{
    public bool Wants(uint job)
    {
        if (State != 2 || job is < 8 or > 18) return false;
        var bit = 1u << (int)(job - 8);
        return First < FirstRequired && ((Jobs >> 16) & bit) != 0 || Second < SecondRequired && (Jobs & bit) != 0;
    }

    public bool CanStart(uint activeMission, uint job, long now)
        => activeMission == 0 && Wants(job) && Ends > now;
}

/// <summary>Local evidence of a collection-point hand-in. An unavailable class score is recorded as -1.</summary>
internal readonly record struct CriticalReward(int Credits, int PlanetCredits, long ClassScore, bool Gold)
{
    public bool Confirmed(uint activeMission, bool collectionConfirmed, CriticalReward current)
        => activeMission == 0 && (collectionConfirmed || current.Credits > Credits || current.PlanetCredits > PlanetCredits ||
            ClassScore >= 0 && current.ClassScore > ClassScore || !Gold && current.Gold);
}

internal enum CosmicBoundary { PlayerOperation, GoalReached, Critical, Errands }

internal static class CriticalSchedule
{
    // Taking an alert changes the run. Only consult it once prior commitments and completion are settled.
    public static CosmicBoundary BetweenMissions(bool playerOperation, bool goalReached, Func<bool> tryCritical)
    {
        if (playerOperation) return CosmicBoundary.PlayerOperation;
        if (goalReached) return CosmicBoundary.GoalReached;
        return tryCritical() ? CosmicBoundary.Critical : CosmicBoundary.Errands;
    }
}
