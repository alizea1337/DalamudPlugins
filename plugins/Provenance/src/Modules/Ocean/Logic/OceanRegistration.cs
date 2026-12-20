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
    private long queueEntered, enteredBy, readyOffer, nextClick;
    private uint offerDuty;
    private int clicks;
    private long? verifyBy, boardBy;
    private bool seen;

    internal string QueueEndedReason => step == Step.HandedOff ? L("The unverified voyage offer was left to you in the Duty Finder.")
        : L("The game has no active registration for this sailing.");

    public bool Confirmed => step == Step.Confirmed;
    internal uint DutyId => dutyId;
    internal bool Verifying => verifyBy.HasValue;
    internal bool AwaitingQueue(long confirmedAt, long now) => !seen && now < confirmedAt + 12;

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

    /// <summary>Commence: the queue the run saw start after its click pops the voyage's own duty, which only Dryskthota can queue.</summary>
    public bool OwnsOffer(uint duty) => seen && MatchesDuty(duty);

    /// <summary>Withdrawal needs full proof: the queue names the voyage and still has the entry time written for the click.</summary>
    public bool OwnsQueuedDuty(uint duty, long entered) => queueEntered != 0 && entered <= enteredBy && OwnsOffer(duty);

    // A pop ready more than two seconds before the click is an earlier one the game hasn't rewritten yet.
    private static bool ReadyBefore(long readyAt, long confirmedAt) => readyAt > 0 && readyAt < confirmedAt - 2;

    // The run sees no queue up to its click (OceanBoarding fails on one), so the first queue within 12 seconds is the
    // registration. The game fills an NPC registration's entries, class job and entry time differently from a Duty
    // Finder queue (report 2026-12-20: none of them proved the voyage), and the entries may still hold an earlier
    // queue's values, so they don't decide it; the voyage's own pop does. A queue that ends or another duty's pop ends
    // the wait. OceanBoarding bounds the wait at the sailing's boarding time limit.
    // Other includes an unreadable Duty Finder sample.
    internal string? QueueProblem(OceanQueueState state, long confirmedAt, long now, long entered = 0, uint? poppedDuty = 0,
        long readyAt = 0)
    {
        if (ReadyBefore(readyAt, confirmedAt)) poppedDuty = 0; // an old reading, not another duty
        if (state is OceanQueueState.Queued or OceanQueueState.Ready)
        {
            if (!seen)
            {
                if (now >= confirmedAt + 12) return HandOff();
                seen = true;
            }
            verifyBy = null;
            // Pending and Queued may write slightly different times inside the window. A time after it drops the kept
            // one: withdrawal loses its proof, but the queue never passed through None, so the wait goes on.
            if (queueEntered == 0 && entered > 0 && entered >= confirmedAt - 1 && entered <= confirmedAt + 12)
                (queueEntered, enteredBy) = (entered, confirmedAt + 12);
            else if (queueEntered != 0 && entered > enteredBy) queueEntered = 0;
            // The game can put us back in the same queue if another player misses the duty confirmation.
            if (state == OceanQueueState.Queued) { boardBy = null; return null; }
        }
        if (now >= boardBy) return L("The duty did not begin before the boarding time limit.");
        if (state == OceanQueueState.None && boardBy == null && !AwaitingQueue(confirmedAt, now)) return QueueEndedReason;
        // Zero means the ready entry is still empty. Null is a known roulette.
        if (state == OceanQueueState.Ready && poppedDuty != 0 && (poppedDuty is not { } duty || !MatchesDuty(duty)))
            return L("A different duty is ready. Check the Duty Finder window.");
        if (!seen) verifyBy ??= confirmedAt + 15;
        return now >= verifyBy ? HandOff() : null;
    }

    internal string Evidence => $"queue seen {seen}, kept entry time {queueEntered}";

    private string HandOff()
    {
        step = Step.HandedOff; // Stop only cleans up a confirmed registration.
        return QueueEndedReason;
    }

    // A new offer is clicked from its second reading on, so a pop still being written isn't taken on its first frame.
    public bool ClaimClick(uint poppedDuty, long confirmedAt, long readyAt, long now)
    {
        if (!OwnsOffer(poppedDuty) || ReadyBefore(readyAt, confirmedAt)) return false;
        if (readyOffer != readyAt || offerDuty != poppedDuty)
        {
            (readyOffer, offerDuty, clicks, nextClick) = (readyAt, poppedDuty, 0, 0);
            return false;
        }
        if (clicks >= 2 || now < nextClick) return false;
        clicks++;
        nextClick = now + 4;
        boardBy ??= now + 75;
        return true;
    }
}
