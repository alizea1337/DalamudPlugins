namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Whether a teleport asked for now costs gil or an Aetheryte Ticket, by the game's own rule (its Teleport Settings, "Aetheryte Ticket
/// Usage", read as its Telepo.Teleport does). Where the game asks, gil goes only with a No.
/// </summary>
/// <param name="Tickets">Aetheryte Tickets in the bags.</param>
/// <param name="Setting">
/// 0: the game asks every time; 1: it always uses a ticket; 2: never; 3: it asks, and 4: it uses one, for a price from
/// <paramref name="Allowance"/> on. Anything else, or null (not read), counts as gil.
/// </param>
/// <param name="Allowance">The game's gil allowance for settings 3 and 4.</param>
/// <param name="Answer">The player's choice in Provenance for the game's question.</param>
public readonly record struct TeleportPayment(int Tickets, uint? Setting, uint Allowance, TicketUse Answer)
{
    /// <summary>
    /// A ticket pays a teleport of this price for certain: the game takes one without asking, or it asks and "Use a ticket" is chosen
    /// (<see cref="TeleportTicket"/>). Should Provenance's Yes ever not come, the game waits: no gil goes before a No.
    /// </summary>
    public bool ByTicket(long price)
        => Tickets > 0 && (Setting is 1 || Setting is 4 && price >= Allowance) || Asked(price) && Answer == TicketUse.UseTicket;

    /// <summary>
    /// No gil can go for a teleport of this price: a ticket pays it for certain, or the game asks and the bags don't hold the price, so only a
    /// ticket can pay it (never with "Pay gil" chosen).
    /// </summary>
    public bool NoGil(long price, long inBags) => ByTicket(price) || Asked(price) && Answer != TicketUse.PayGil && price > inBags;

    /// <summary>The bags hold the price of a teleport, or a ticket can pay it.</summary>
    public bool CanPay(long price, long inBags) => price <= inBags || NoGil(price, inBags);

    private bool Asked(long price) => Tickets > 0 && (Setting is 0 || Setting is 3 && price >= Allowance);
}
