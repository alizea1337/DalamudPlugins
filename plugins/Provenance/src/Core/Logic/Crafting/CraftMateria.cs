using System;

namespace Provenance.Core.Logic.Crafting;

/// <summary>Remember the last confirmed recipe across pauses, including a change to gathering gear.</summary>
internal sealed class CraftMateria
{
    private (uint Id, bool Cosmic)? last;
    private uint craftJob;
    private bool outgoingChecked;
    private DateTime retryAt;

    public bool CheckIncomingGear { get; private set; }

    public void Confirmed(uint id, uint job, bool cosmic)
    {
        last = (id, cosmic);
        craftJob = job;
        outgoingChecked = false;
        CheckIncomingGear = false;
    }

    public void HandBack() => CheckIncomingGear = !outgoingChecked && last is { Cosmic: false };

    // Only call once the intended crafting job is equipped. Its tool can still be at 100%.
    // Remember the switch even if this recipe is deferred before its first synthesis.
    public bool Equipped(uint job)
    {
        if (last is not { Cosmic: false }) return false;
        if (job != craftJob)
        {
            craftJob = job;
            outgoingChecked = false;
            CheckIncomingGear = true;
        }
        return CheckIncomingGear;
    }

    public (uint Id, bool Cosmic)? EligibleLast(DateTime now, uint equippedJob, uint? incomingJob)
    {
        if (now < retryAt || equippedJob != (incomingJob ?? craftJob)) return null;
        var check = incomingJob != null ? CheckIncomingGear : !outgoingChecked;
        return check ? last : null;
    }

    public void End(DateTime now, bool? piecesLeft, bool handedOff = false)
    {
        // A different job's gear says nothing about the pieces that were waiting.
        if (piecesLeft == null) return;
        outgoingChecked = !piecesLeft.Value;
        // A handoff is not a failure. Still check the gear, space and setting again on resume.
        retryAt = piecesLeft.Value && !handedOff ? now.AddMinutes(5) : default;
        CheckIncomingGear = false;
    }
}
