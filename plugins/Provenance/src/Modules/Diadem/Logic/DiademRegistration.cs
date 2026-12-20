using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Logic;

public enum DiademQueueState { Other, None, Queued, Ready }

/// <summary>
/// The Duty Finder after Aurvael's Yes (server-time seconds). The run sees no queue up to its Yes (DiademAccess fails on
/// one), so the first queue within 12 seconds is the registration. The game fills an NPC registration's entries, class job
/// and entry time differently from a Duty Finder queue (Ocean's report 2026-12-20: none of them proved the voyage), and the
/// entries may still hold an earlier queue's values, so they don't decide it; the Diadem's own pop does. A queue that ends,
/// or another duty's pop, ends the wait. DiademAccess bounds the whole wait.
/// </summary>
public sealed class DiademRegistration(uint dutyId, long registeredAt)
{
    private bool seen, handedOff, clicked;
    private long queueEntered, enteredBy, readyOffer, nextClick;
    private uint offerDuty;
    private int clicks;
    private long? verifyBy;

    public bool AwaitingQueue(long now) => !seen && now < registeredAt + 12;

    /// <summary>The offer was left to the player: no withdrawal and no follow-up message.</summary>
    public bool HandedOff => handedOff;

    internal string Evidence => $"queue seen {seen}, kept entry time {queueEntered}";

    private bool OwnsOffer(uint duty) => seen && !handedOff && dutyId != 0 && duty == dutyId;

    /// <summary>Withdrawal needs full proof: the queue names the Diadem and still has an entry time written for the Yes
    /// (Pending and Queued may write slightly different times inside the window).</summary>
    public bool OwnsQueuedDuty(uint? queuedDuty, long entered)
        => queueEntered != 0 && entered >= registeredAt - 1 && entered <= enteredBy && queuedDuty is { } duty && OwnsOffer(duty);

    // A pop ready more than two seconds before the Yes is an earlier one the game hasn't rewritten yet.
    private bool ReadyBefore(long readyAt) => readyAt > 0 && readyAt < registeredAt - 2;

    /// <summary>Null while the entry should go on waiting; otherwise why it stops. Other includes an unreadable Duty Finder.</summary>
    public string? Problem(DiademQueueState state, long now, long entered = 0, uint? poppedDuty = 0, long readyAt = 0)
    {
        if (ReadyBefore(readyAt)) poppedDuty = 0; // an old reading, not another duty
        if (state is DiademQueueState.Queued or DiademQueueState.Ready)
        {
            if (!seen)
            {
                if (now >= registeredAt + 12) return HandOff();
                seen = true;
            }
            verifyBy = null;
            // A time inside the window after the Yes is kept for withdrawal; any other time only costs that proof.
            if (queueEntered == 0 && entered >= registeredAt - 1 && entered <= registeredAt + 12)
                (queueEntered, enteredBy) = (entered, registeredAt + 12);
            else if (queueEntered != 0 && entered > enteredBy) queueEntered = 0;
            if (state == DiademQueueState.Queued) { clicked = false; return null; }
        }
        // After Commence the duty loads and the queue reads None; DiademAccess's deadline bounds that wait.
        if (state == DiademQueueState.None && !clicked && !AwaitingQueue(now)) return L("The game has no active Diadem registration.");
        // Zero means the ready entry is still empty. Null is a known roulette.
        if (state == DiademQueueState.Ready && poppedDuty != 0 && (poppedDuty is not { } duty || duty != dutyId))
            return L("A different duty is ready. Check the Duty Finder window.");
        if (!seen) verifyBy ??= registeredAt + 15;
        return now >= verifyBy ? HandOff() : null;
    }

    private string HandOff()
    {
        handedOff = true; // Stop then only tells the player to check the Duty Finder.
        return L("The unverified Diadem offer was left to you in the Duty Finder.");
    }

    /// <summary>A new offer is clicked from its second reading on, so a pop still being written isn't taken on its first frame.</summary>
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
        if (clicks >= 2 || now < nextClick) return false;
        clicks++;
        nextClick = now + 4;
        clicked = true;
        return true;
    }
}
