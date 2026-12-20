using System.Collections.Generic;
using Provenance.Core.Logic.Text;

namespace Provenance.Core.Logic.Nav.Move;

internal enum TicketStep { None, Ask, Choosing, Travelling, Timeout, Interrupted, Stale }

/// <summary>How Provenance answers the game's question whether to spend an Aetheryte Ticket on a teleport.</summary>
public enum TicketUse { Ask, UseTicket, PayGil }

/// <summary>Created only for a newly accepted request with an active server wait or a fresh ticket invoker.</summary>
internal sealed class TeleportTicket(long started, uint previous, uint issued)
{
    private uint owner = issued != previous ? issued : 0;
    public bool Finished { get; private set; }
    public bool Asked { get; private set; }
    private long? answered;
    private bool castSeen;
    private long? stoppedAt;

    private const int TravelReplyLimit = 15_000;

    // A caller waiting for Travel may yield to the ticket window. Only Observe can claim a
    // delayed invoker, recognise the actual question or record that the player has answered.
    // Before Observe claims an owner the game's invoker can lag the window by a frame, so any dialog within the reply
    // limit counts (the caller waits instead of failing; a window Observe never claims ends the wait at the limit).
    // Once claimed, only the owner's window while it is still the current invoker.
    public bool OwnsTravelWindow(long now, uint invoker, uint dialog) =>
        !Finished && answered == null && dialog != 0 &&
        (owner != 0 ? owner == dialog && invoker == dialog : now - started < TravelReplyLimit);

    public TicketStep Observe(long now, bool pending, bool casting, bool busy, uint invoker, uint dialog,
        string? text, IReadOnlyList<QuestionShape> known, bool? congested = null)
    {
        if (Finished) return TicketStep.None;
        if (Asked)
        {
            // The player may have chosen gil or a ticket. Never request another cast after either answer.
            if (answered == null && !casting && owner == invoker && owner == dialog)
                return now - started >= 60_000 ? TicketStep.Timeout : TicketStep.Choosing;
            answered ??= now;
            if (now - answered.Value >= 45_000) return TicketStep.Timeout;
            // The caller handles loading first. A flicker of the casting flag is not an interruption.
            if (casting) { castSeen = true; stoppedAt = null; }
            else if (castSeen)
            {
                stoppedAt ??= now;
                // Allow the teleport animation and a slow zone server before declaring the cast lost.
                if (now - stoppedAt >= 15_000) return TicketStep.Interrupted;
            }
            return TicketStep.Travelling;
        }

        if (casting) { Finished = true; return TicketStep.None; }
        // The server can clear pending in the frame it supplies the new invoker. An earlier frame with
        // neither pending nor an owner ends this watch, so a later dialog cannot revive it.
        // Travel watches for a congestion refusal until its normal 15 s retry. Homecoming retries after 10 s.
        var replyLimit = congested.HasValue ? TravelReplyLimit : 10_000;
        if (owner == 0 && invoker != previous && now - started < replyLimit) owner = invoker;
        if (!busy && owner != 0 && owner == invoker && owner == dialog && QuestionShape.AnyFits(text, known))
        {
            Asked = true;
            return TicketStep.Ask;
        }

        if (pending && congested != true && now - started >= replyLimit) return TicketStep.Stale;
        // A late owner may arrive one frame before the question is ready, even as pending clears.
        if (!pending && (owner == 0 || invoker != owner || now - started >= replyLimit)) Finished = true;
        return TicketStep.None;
    }
}
