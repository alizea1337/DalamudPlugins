using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Nav.Links;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Ocean.Logic;

public enum OceanQueueState { Other, None, Queued, Ready }

/// <summary>One conversation with the registrar. Only a confirmed voyage owns its matching Duty Finder offer.</summary>
public sealed class OceanRegistration(string register, string destination, string question, string partyQuestion, uint dutyId)
{
    private enum Step { Register, Destination, Question, Confirmed, HandedOff }
    private Step step;
    private long queueEntered, readyOffer, nextClick;
    private int clicks;
    private long? verifyBy, boardBy;
    private bool sawQueue;

    internal string QueueEndedReason => step == Step.HandedOff ? L("The unverified voyage offer was left to you in the Duty Finder.")
        : L("The game has no active registration for this sailing.");

    public bool Confirmed => step == Step.Confirmed;
    internal bool Verifying => verifyBy.HasValue;
    internal bool AwaitingQueue(long confirmedAt, long now) => !sawQueue && now < confirmedAt + 12;

    public bool TrySelect(IReadOnlyList<string> entries, Action<int> select)
    {
        if (step is not (Step.Register or Step.Destination)) return false;
        var wanted = step == Step.Register ? register : destination;
        var match = -1;
        for (var i = 0; i < entries.Count; i++)
        {
            if (!MenuText.Same(entries[i], wanted)) continue;
            if (match >= 0) return false;
            match = i;
        }
        if (match < 0) return false;
        select(match);
        step = step == Step.Register ? Step.Destination : Step.Question;
        return true;
    }

    public bool TryConfirm(string displayed, Func<bool> click)
    {
        // The game can go straight to the named question when it offers only one destination.
        if (step is not (Step.Destination or Step.Question)) return false;
        if (!MenuText.Same(displayed, question) && !MenuText.Same(displayed, partyQuestion)) return false;
        if (!click()) return false;
        step = Step.Confirmed;
        return true;
    }

    public bool MatchesDuty(uint poppedDutyId) => Confirmed && dutyId != 0 && poppedDutyId == dutyId;

    public bool OwnsQueuedDuty(uint onlyDuty, long confirmedAt, long entered)
    {
        if (!MatchesDuty(onlyDuty) || entered <= 0 || entered < confirmedAt - 1 || entered > confirmedAt + 12) return false;
        if (queueEntered == 0) queueEntered = entered;
        return queueEntered == entered;
    }

    // Both queued states use the same ownership evidence. Other includes an unreadable Duty Finder sample.
    internal string? QueueProblem(OceanQueueState state, long confirmedAt, long now, uint? queuedDuty = 0,
        long entered = 0, uint? poppedDuty = 0)
    {
        if (state == OceanQueueState.Queued)
        {
            sawQueue = true;
            boardBy = null;
            if (OwnsQueuedDuty(queuedDuty ?? 0, confirmedAt, entered))
            {
                verifyBy = null;
                return null;
            }
            if (queueEntered != 0 && entered > 0 && entered != queueEntered) return HandOff();
            verifyBy ??= (queueEntered == 0 ? confirmedAt : now) + 15;
        }
        if (now >= boardBy) return L("The duty did not begin before the boarding time limit.");
        if (state == OceanQueueState.None && boardBy == null && !AwaitingQueue(confirmedAt, now)) return QueueEndedReason;
        // Zero means the ready entry is still empty. Null is a known non-regular duty.
        if (state == OceanQueueState.Ready && poppedDuty != 0)
        {
            if (poppedDuty is not { } duty || !MatchesDuty(duty)) return L("A different duty is ready. Check the Duty Finder window.");
            if (!OwnsOffer(duty, confirmedAt, entered, queuedDuty == 0 || queuedDuty == duty)) return HandOff();
            verifyBy = null;
            return null;
        }
        if (queueEntered == 0) verifyBy ??= confirmedAt + 15;
        return now >= verifyBy ? HandOff() : null;
    }

    private string HandOff()
    {
        step = Step.HandedOff; // Stop only cleans up a confirmed registration.
        return QueueEndedReason;
    }

    // Allow a short delay registering an immediate pop. Once seen, its entry timestamp must match exactly.
    public bool OwnsOffer(uint poppedDuty, long confirmedAt, long entered, bool matchingQueue = true)
        => matchingQueue && (queueEntered != 0 || entered <= confirmedAt + 3) && OwnsQueuedDuty(poppedDuty, confirmedAt, entered);

    public bool ClaimClick(uint poppedDuty, long confirmedAt, long entered, long readyAt, long now)
    {
        if (!OwnsOffer(poppedDuty, confirmedAt, entered)) return false;
        if (readyOffer != readyAt) { readyOffer = readyAt; clicks = 0; nextClick = 0; }
        if (clicks >= 2 || now < nextClick) return false;
        clicks++;
        nextClick = now + 4;
        boardBy ??= now + 75;
        return true;
    }
}
