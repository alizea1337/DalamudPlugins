using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Duties;
using Provenance.Core.Logic.Nav.Links;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Ocean.Logic;

/// <summary>One conversation with the registrar. Only a confirmed voyage owns its matching Duty Finder offer.</summary>
public sealed class OceanRegistration(string register, string destination, string question, string partyQuestion, uint dutyId)
{
    /// <summary>Seconds the voyage may take to begin after the first Commence click.</summary>
    public const long BoardingLimit = 75;

    private enum Step { Register, Destination, Question, Confirmed, HandedOff }
    private Step step;
    private const long QuietFor = 5;
    private const int MostTalksAgain = 2;
    private long? quietSince;
    private int talksAgain;
    /// <summary>The registrar's queue rules, timed from the click; made when the click confirms the voyage.</summary>
    private NpcDutyRegistration? queue;

    internal string QueueEndedReason => step == Step.HandedOff ? L("The unverified voyage offer was left to you in the Duty Finder.")
        : L("The game has no active registration for this sailing.");

    public bool Confirmed => step == Step.Confirmed;
    internal uint DutyId => dutyId;
    internal bool Verifying => queue?.Verifying == true;
    internal bool AwaitingQueue(long now) => queue?.AwaitingQueue(now) == true;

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

    /// <param name="confirmedAt">The click's server time (seconds): the queue rules are timed from it.</param>
    public bool TryConfirm(string displayed, Func<bool> click, long confirmedAt)
    {
        // The game can go straight to the named question when it offers only one destination.
        if (step is not (Step.Destination or Step.Question)) return false;
        if (!MenuText.Same(displayed, question) && !MenuText.Same(displayed, partyQuestion)) return false;
        if (!click()) return false;
        step = Step.Confirmed;
        queue = new(dutyId, confirmedAt, BoardingLimit);
        return true;
    }

    /// <summary>
    /// After a click on her that the game took: whether to click her again, because nothing of the conversation has been up for
    /// <see cref="QuietFor"/> seconds. At most <see cref="MostTalksAgain"/> times, and never once the voyage is confirmed. The new
    /// conversation starts at her first menu.
    /// </summary>
    /// <param name="quiet">None of her windows is open and the game isn't busy with a scene.</param>
    /// <param name="now">The server time (seconds).</param>
    public bool TalkAgain(bool quiet, long now)
    {
        if (!quiet || step is Step.Confirmed or Step.HandedOff)
        {
            quietSince = null;
            return false;
        }
        quietSince ??= now;
        if (now - quietSince < QuietFor || talksAgain >= MostTalksAgain) return false;
        talksAgain++;
        quietSince = null;
        step = Step.Register;
        return true;
    }

    public bool MatchesDuty(uint poppedDutyId) => Confirmed && dutyId != 0 && poppedDutyId == dutyId;

    /// <summary>Commence: the queue the run saw start after its click pops the voyage's own duty, which only Dryskthota can queue.</summary>
    public bool OwnsOffer(uint duty) => Confirmed && queue?.OwnsOffer(duty) == true;

    /// <summary>Withdrawal needs full proof: the queue names the voyage and still has the entry time written for the click.</summary>
    public bool OwnsQueuedDuty(uint? duty, long entered) => Confirmed && queue?.OwnsQueuedDuty(duty, entered) == true;

    // See NpcDutyRegistration. OceanBoarding bounds the wait at the sailing's boarding time limit.
    internal string? QueueProblem(DutyQueueState state, long now, long entered = 0, uint? poppedDuty = 0, long readyAt = 0)
    {
        // Only a confirmed voyage reads the queue (OceanBoarding waits on it from the click on).
        if (queue == null) return QueueEndedReason;
        var outcome = queue.Read(state, now, entered, poppedDuty, readyAt);
        if (outcome == RegistrationOutcome.HandedOff) step = Step.HandedOff; // Stop only cleans up a confirmed registration.
        return outcome switch
        {
            RegistrationOutcome.Wait => null,
            RegistrationOutcome.CommenceTimedOut => L("The duty did not begin before the boarding time limit."),
            RegistrationOutcome.OtherDutyReady => L("A different duty is ready. Check the Duty Finder window."),
            _ => QueueEndedReason,
        };
    }

    internal string Evidence => queue?.Evidence ?? "not confirmed";

    public bool ClaimClick(uint poppedDuty, long readyAt, long now) => Confirmed && queue!.ClaimClick(poppedDuty, readyAt, now);
}
