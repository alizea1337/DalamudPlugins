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

    public bool MayCommence(uint poppedDutyId) => Confirmed && dutyId != 0 && poppedDutyId == dutyId;

    public bool OwnsQueuedDuty(uint onlyDuty, long confirmedAt, long entered)
    {
        if (!MayCommence(onlyDuty) || entered <= 0 || entered < confirmedAt - 1 || entered > confirmedAt + 12) return false;
        if (queueEntered == 0) queueEntered = entered;
        return queueEntered == entered;
    }

    public bool ClaimClick(uint poppedDuty, long readyAt, long now)
    {
        if (!MayCommence(poppedDuty)) return false;
        if (readyOffer != readyAt) { readyOffer = readyAt; clicks = 0; nextClick = 0; }
        if (clicks >= 2 || now < nextClick) return false;
        clicks++;
        nextClick = now + 4;
        return true;
    }
}
