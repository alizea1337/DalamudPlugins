using System.Collections.Generic;
using Provenance.Core.Logic.Text;

namespace Provenance.Core.Logic.Nav.Move;

internal enum TicketStep { None, Held, Ask, Choosing, Travelling, Timeout, Interrupted, Stale }

/// <summary>How Provenance answers the game's question whether to spend an Aetheryte Ticket on a teleport.</summary>
public enum TicketUse { Ask, UseTicket, PayGil }

/// <summary>
/// The game's ticket question for one teleport Provenance asked for ("asking": the game holds that teleport back until the question is answered).
/// It takes no other teleport meanwhile, so the next ticket window belongs to this one.
/// </summary>
internal sealed class TeleportTicket(long started, uint previous, uint issued)
{
    /// <summary>
    /// The watch for a teleport the game just took. The window comes a frame or more later, so the game's word that it asks counts. Null when it
    /// doesn't ask: the teleport is on its way, and a ticket window after it is the player's own.
    /// </summary>
    /// <param name="before">The ticket window's id before the teleport was asked for, <paramref name="after"/> right after it.</param>
    public static TeleportTicket? For(long now, bool asking, uint before, uint after)
        => asking || after != 0 && after != before ? new(now, before, after) : null;

    private uint owner = issued != previous ? issued : 0;
    public bool Finished { get; private set; }
    public bool Asked { get; private set; }
    /// <summary>
    /// No other teleport is to be tried after this one: the player saw the question, or the game still holds the teleport back for it.
    /// Not once a watch ended after Provenance's own answer (<see cref="AnsweredForThePlayer"/>).
    /// </summary>
    public bool LeftToPlayer => Asked && !Finished || stale;
    private bool stale;
    private bool ours;
    /// <summary>The busy server's refusal was there before the answer, so it isn't this teleport's.</summary>
    private bool refusedBefore;
    private long? answered;
    private bool castSeen;
    private long? stoppedAt;

    /// <summary>
    /// Provenance clicked the player's standing answer (<see cref="TicketUse"/>). A teleport the busy server then refuses, or whose cast is
    /// broken off, ends this watch: the trip may ask for it again as for any other, and the same answer is given again.
    /// </summary>
    public void AnsweredForThePlayer() => ours = true;

    /// <summary>
    /// Another trip, or the same one after a pause, goes on with this teleport while the game still asks: the limits start afresh. What was
    /// asked stays asked, so the question is neither put to the player nor answered a second time.
    /// </summary>
    public void TakenOver(long now)
    {
        started = now;
        (answered, stoppedAt, castSeen, refusedBefore, stale) = (null, null, false, false, false);
    }

    private const int TravelReplyLimit = 15_000;

    // A caller waiting for Travel may yield to the ticket window. Only Observe can claim a
    // delayed invoker, recognise the actual question or record that the player has answered.
    // Before Observe claims an owner the game's invoker can lag the window by a frame, so any dialog within the reply
    // limit counts (the caller waits instead of failing; a window Observe never claims ends the wait at the limit).
    // Once claimed, only the owner's window while it is still the current invoker.
    public bool OwnsTravelWindow(long now, uint invoker, uint dialog) =>
        !Finished && answered == null && dialog != 0 &&
        (owner != 0 ? owner == dialog && invoker == dialog : now - started < TravelReplyLimit);

    /// <param name="held">The answer needs the Yes, which is still greyed out (<see cref="Run.YesHold"/> bounds it): the reply limits wait too.</param>
    public TicketStep Observe(long now, bool asking, bool casting, bool busy, uint invoker, uint dialog,
        string? text, IReadOnlyList<QuestionShape> known, bool? congested = null, bool held = false)
    {
        if (Finished) return TicketStep.None;
        if (Asked)
        {
            // The player may have chosen gil or a ticket. Never request another cast after either answer of theirs.
            if (answered == null && !casting && owner == invoker && owner == dialog)
                return now - started >= 60_000 ? TicketStep.Timeout : TicketStep.Choosing;
            answered ??= now;
            // The caller handles loading first. A flicker of the casting flag is not an interruption.
            if (casting) { castSeen = true; stoppedAt = null; }
            else if (castSeen) stoppedAt ??= now;
            // Allow the teleport animation and a slow zone server before declaring the cast lost.
            if (ours && (congested == true && !refusedBefore || !casting && now - (stoppedAt ?? answered) >= 15_000))
            {
                Finished = true;
                return TicketStep.None;
            }
            if (now - answered.Value >= 45_000) return TicketStep.Timeout;
            return now - stoppedAt >= 15_000 ? TicketStep.Interrupted : TicketStep.Travelling;
        }

        if (casting) { Finished = true; return TicketStep.None; }
        // The game can stop asking in the frame it supplies the new invoker. An earlier frame with
        // neither the question nor an owner ends this watch, so a later dialog cannot revive it.
        // Travel watches for a congestion refusal until its normal 15 s retry. Homecoming retries after 10 s.
        var replyLimit = congested.HasValue ? TravelReplyLimit : 10_000;
        if (owner == 0 && invoker != previous && now - started < replyLimit) owner = invoker;
        if (!busy && owner != 0 && owner == invoker && owner == dialog && QuestionShape.AnyFits(text, known))
        {
            if (held) return TicketStep.Held;
            Asked = true;
            refusedBefore = congested == true;
            return TicketStep.Ask;
        }

        if (asking && congested != true && now - started >= replyLimit)
        {
            stale = true;
            return TicketStep.Stale;
        }
        // A late owner may arrive one frame before the question is ready, even as the game stops asking.
        if (!asking && (owner == 0 || invoker != owner || now - started >= replyLimit)) Finished = true;
        return TicketStep.None;
    }
}
