using System;

namespace Provenance.Core.Logic.Crafting;

/// <summary>Remember the last confirmed recipe across pauses, including a change to gathering gear.</summary>
internal sealed class CraftMateria
{
    private (uint Id, bool Cosmic)? last;
    private uint lastJob;
    private DateTime retryAt;

    public bool AfterGathering { get; private set; }

    public void Confirmed(uint id, uint job, bool cosmic)
    {
        last = (id, cosmic);
        lastJob = job;
        AfterGathering = false;
    }

    public void HandBack() => AfterGathering = last is { Cosmic: false };

    // Normally check the outgoing gear. After a gathering window, wait for the intended
    // crafting job to be equipped before checking what is now at 100%.
    public (uint Id, bool Cosmic)? EligibleLast(DateTime now, uint equippedJob, uint? resumingJob)
    {
        if (now < retryAt || resumingJob != null && !AfterGathering) return null;
        return equippedJob == (resumingJob ?? lastJob) ? last : null;
    }

    public void End(DateTime now, bool? piecesLeft, bool handedOff = false)
    {
        // A different job's gear says nothing about the pieces that were waiting.
        if (piecesLeft == null) return;
        if (!piecesLeft.Value) last = null;
        // A handoff is not a failure. Still check the gear, space and setting again on resume.
        retryAt = piecesLeft.Value && !handedOff ? now.AddMinutes(5) : default;
        AfterGathering = false;
    }
}
