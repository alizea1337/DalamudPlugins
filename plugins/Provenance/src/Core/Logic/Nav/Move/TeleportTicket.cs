using System.Collections.Generic;
using Provenance.Core.Logic.Text;

namespace Provenance.Core.Logic.Nav.Move;

internal enum TicketStep { None, Ask, Choosing, Travelling, Timeout, Stale }

/// <summary>Created only for a newly accepted request with an active server wait or a fresh ticket invoker.</summary>
internal sealed class TeleportTicket(long started, uint previous, uint issued)
{
    private uint owner = issued != previous ? issued : 0;
    public bool Finished { get; private set; }
    public bool Asked { get; private set; }
    private long? answered;

    public TicketStep Observe(long now, bool pending, bool casting, bool busy, uint invoker, uint dialog,
        string? text, IReadOnlyList<QuestionShape> known)
    {
        if (Finished) return TicketStep.None;
        if (Asked)
        {
            // The player may have chosen gil or a ticket. Never request another cast after either answer.
            if (answered == null && !casting && owner == invoker && owner == dialog)
                return now - started >= 60_000 ? TicketStep.Timeout : TicketStep.Choosing;
            answered ??= now;
            return now - answered.Value >= 45_000 ? TicketStep.Timeout : TicketStep.Travelling;
        }

        if (casting) { Finished = true; return TicketStep.None; }
        // The server can clear pending in the frame it supplies the new invoker. An earlier frame with
        // neither pending nor an owner ends this watch, so a later dialog cannot revive it.
        if (owner == 0 && invoker != previous && now - started < 10_000) owner = invoker;
        if (!busy && owner != 0 && owner == invoker && owner == dialog && QuestionShape.AnyFits(text, known))
        {
            Asked = true;
            return TicketStep.Ask;
        }

        if (pending && now - started >= 10_000) return TicketStep.Stale;
        if (!pending && (owner == 0 || invoker != owner || now - started >= 2_000)) Finished = true;
        return TicketStep.None;
    }
}
