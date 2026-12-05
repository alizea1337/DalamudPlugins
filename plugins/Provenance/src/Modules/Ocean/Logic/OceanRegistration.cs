using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Modules.Ocean.Logic;

/// <summary>One conversation with the registrar. Only a confirmed voyage owns its matching Duty Finder offer.</summary>
public sealed class OceanRegistration(string register, string destination, string question, string partyQuestion, uint dutyId)
{
    private enum Step { Register, Destination, Question, Confirmed }
    private Step step;
    private long queueEntered, readyOffer, nextClick;
    private int clicks;
    private bool leftForPlayer;

    internal string QueueEndedReason => leftForPlayer ? "The unverified voyage offer was left to you in the Duty Finder."
        : "The game has no active registration for this sailing.";

    public bool Confirmed => step == Step.Confirmed;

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

    internal string? OfferProblem(uint poppedDuty, long confirmedAt, long entered, bool matchingQueue = true)
    {
        // Allow a short delay registering an immediate pop. Once seen, its entry timestamp must match exactly.
        var owned = matchingQueue && (queueEntered != 0 || entered <= confirmedAt + 3) && OwnsQueuedDuty(poppedDuty, confirmedAt, entered);
        leftForPlayer = !owned;
        return owned ? null : QueueEndedReason;
    }

    public bool OwnsOffer(uint poppedDuty, long confirmedAt, long entered, bool matchingQueue = true)
        => OfferProblem(poppedDuty, confirmedAt, entered, matchingQueue) == null;

    public bool ClaimClick(uint poppedDuty, long confirmedAt, long entered, long readyAt, long now)
    {
        if (!OwnsOffer(poppedDuty, confirmedAt, entered)) return false;
        if (readyOffer != readyAt) { readyOffer = readyAt; clicks = 0; nextClick = 0; }
        if (clicks >= 2 || now < nextClick) return false;
        clicks++;
        nextClick = now + 4;
        return true;
    }
}
