namespace Provenance.Core.Logic.Duties;

/// <summary>The Duty Finder's queue state as an NPC registration reads it. Other includes an unreadable Duty Finder.</summary>
public enum DutyQueueState { Other, None, Queued, Ready, Accepted }

/// <summary>What one Duty Finder reading means for the registration. Every outcome but Wait stops the entry.</summary>
public enum RegistrationOutcome
{
    Wait,
    /// <summary>The offer couldn't be proved ours and was left to the player: no withdrawal, no follow-up message.</summary>
    HandedOff,
    /// <summary>The queue ended (or never started) before Commence was clicked.</summary>
    QueueEnded,
    OtherDutyReady,
    /// <summary>The duty didn't begin within the commence limit after the first Commence click, the player's included.</summary>
    CommenceTimedOut,
}

/// <summary>
/// A duty an NPC queues after the player's Yes (server-time seconds), such as Ocean Fishing or the Diadem. The run sees no
/// queue up to its Yes (the caller fails on one), so the first queue within <see cref="QueueWindow"/> seconds is the
/// registration. The game fills an NPC registration's entries, class job and entry time differently from a Duty Finder
/// queue (Ocean's report 2026-12-20: none of them proved the voyage), and the entries may still hold an earlier queue's
/// values, so they don't decide it; the duty's own pop does. A queue that ends before Commence, or another duty's pop,
/// ends the wait. The caller bounds the whole wait.
/// </summary>
/// <param name="commenceLimit">Seconds the duty may take to begin after the first Commence click, the player's included; 0 leaves it to the caller.</param>
public sealed class NpcDutyRegistration(uint dutyId, long registeredAt, long commenceLimit = 0)
{
    /// <summary>Seconds after the Yes in which the first queue is the registration.</summary>
    public const long QueueWindow = 12;
    /// <summary>Seconds after the Yes by which an unreadable or unseen queue is handed off.</summary>
    public const long VerifyLimit = 15;
    /// <summary>A pop ready more than this before the Yes is an earlier one the game hasn't rewritten yet.</summary>
    public const long OldPopSlack = 2;
    /// <summary>Pending and Queued may write an entry time up to this much before the Yes.</summary>
    public const long EntrySlack = 1;
    public const int MaxClicks = 2;
    /// <summary>Seconds between two Commence clicks on one offer.</summary>
    public const long ClickGap = 4;

    private bool seen, handedOff, offered, commenced;
    private long queueEntered, enteredBy, readyOffer, nextClick;
    private uint offerDuty;
    private int clicks;
    private long? verifyBy, commenceBy;

    public bool AwaitingQueue(long now) => !seen && now < registeredAt + QueueWindow;

    public bool HandedOff => handedOff;

    /// <summary>Our offer was taken, by the run's click or by the player's own: the duty is loading.</summary>
    public bool Commenced => commenced;

    /// <summary>No queue has been read yet and the hand-off clock runs.</summary>
    public bool Verifying => verifyBy.HasValue;

    internal string Evidence => $"queue seen {seen}, kept entry time {queueEntered}";

    /// <summary>Commence: the queue seen after the Yes pops this duty.</summary>
    public bool OwnsOffer(uint duty) => seen && !handedOff && dutyId != 0 && duty == dutyId;

    /// <summary>Withdrawal needs full proof: the queue names the duty and still has an entry time written for the Yes
    /// (Pending and Queued may write slightly different times inside the window).</summary>
    public bool OwnsQueuedDuty(uint? queuedDuty, long entered)
        => queueEntered != 0 && entered >= registeredAt - EntrySlack && entered <= enteredBy && queuedDuty is { } duty && OwnsOffer(duty);

    private bool ReadyBefore(long readyAt) => readyAt > 0 && readyAt < registeredAt - OldPopSlack;

    /// <summary>Reads one Duty Finder sample. Zero for <paramref name="poppedDuty"/> means the ready entry is still empty;
    /// null is a pop known to be something else (a roulette).</summary>
    public RegistrationOutcome Read(DutyQueueState state, long now, long entered = 0, uint? poppedDuty = 0, long readyAt = 0)
    {
        if (ReadyBefore(readyAt)) poppedDuty = 0; // an old reading, not another duty
        if (state is DutyQueueState.Queued or DutyQueueState.Ready)
        {
            if (!seen)
            {
                if (now >= registeredAt + QueueWindow) return HandOff();
                seen = true;
            }
            verifyBy = null;
            // A time inside the window after the Yes is kept for withdrawal. A later one drops it: withdrawal loses its
            // proof, but the queue never passed through None, so the wait goes on.
            if (queueEntered == 0 && entered > 0 && entered >= registeredAt - EntrySlack && entered <= registeredAt + QueueWindow)
                (queueEntered, enteredBy) = (entered, registeredAt + QueueWindow);
            else if (queueEntered != 0 && entered > enteredBy) queueEntered = 0;
            // The game can put us back in the same queue if another player misses the duty confirmation.
            // The offer is gone then too: the next pop is a new one, even after an offer whose ready time stayed unwritten.
            if (state == DutyQueueState.Queued)
            {
                (offered, commenced, commenceBy, offerDuty, readyOffer) = (false, false, null, 0, 0);
                return RegistrationOutcome.Wait;
            }
            if (poppedDuty is { } popped && OwnsOffer(popped)) offered = true;
        }
        // The player can accept our offer before the run's own click.
        if (state == DutyQueueState.Accepted && offered) Commence(now);
        if (now >= commenceBy) return RegistrationOutcome.CommenceTimedOut;
        // After Commence the duty loads and the queue reads None.
        if (state == DutyQueueState.None && !commenced && !AwaitingQueue(now)) return RegistrationOutcome.QueueEnded;
        if (state == DutyQueueState.Ready && poppedDuty != 0 && (poppedDuty is not { } duty || duty != dutyId))
            return RegistrationOutcome.OtherDutyReady;
        if (!seen) verifyBy ??= registeredAt + VerifyLimit;
        return now >= verifyBy ? HandOff() : RegistrationOutcome.Wait;
    }

    private RegistrationOutcome HandOff()
    {
        handedOff = true;
        return RegistrationOutcome.HandedOff;
    }

    /// <summary>A new offer is clicked from its second reading on, so a pop still being written isn't taken on its first
    /// frame; then at most <see cref="MaxClicks"/> times, <see cref="ClickGap"/> seconds apart.</summary>
    public bool ClaimClick(uint poppedDuty, long readyAt, long now)
    {
        if (!OwnsOffer(poppedDuty) || ReadyBefore(readyAt)) return false;
        // A ready time written after the pop showed is the same offer; another written time is a new one.
        if (offerDuty != poppedDuty || readyOffer != 0 && readyAt != 0 && readyOffer != readyAt)
        {
            (readyOffer, offerDuty, clicks, nextClick) = (readyAt, poppedDuty, 0, 0);
            return false;
        }
        if (readyOffer == 0) readyOffer = readyAt;
        if (clicks >= MaxClicks || now < nextClick) return false;
        clicks++;
        nextClick = now + ClickGap;
        Commence(now);
        return true;
    }

    private void Commence(long now)
    {
        commenced = true;
        if (commenceLimit > 0) commenceBy ??= now + commenceLimit;
    }
}
