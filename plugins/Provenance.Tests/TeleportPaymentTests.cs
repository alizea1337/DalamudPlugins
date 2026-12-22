using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Whether a teleport costs gil or an Aetheryte Ticket: the game's own setting (0 asks, 1 always a ticket, 2 never, 3 asks and 4 takes one
/// from the gil allowance on), the tickets carried, and Provenance's answer where the game asks. What a ticket is certain to pay for is
/// held back by no gil limit.
/// </summary>
public class TeleportPaymentTests
{
    [Theory]
    // The game always uses a ticket: it never asks, so the answer chosen in Provenance doesn't matter.
    [InlineData(1u, 100, TicketUse.Ask, true)]
    [InlineData(1u, 100, TicketUse.PayGil, true)]
    // The game asks every time: with "Use a ticket" Provenance's Yes is the only answer that isn't the player's own.
    [InlineData(0u, 100, TicketUse.UseTicket, true)]
    [InlineData(0u, 100, TicketUse.Ask, false)]
    [InlineData(0u, 100, TicketUse.PayGil, false)]
    // The game never uses one.
    [InlineData(2u, 100, TicketUse.UseTicket, false)]
    // The game asks from the allowance on (500 gil), below it it takes gil without asking.
    [InlineData(3u, 499, TicketUse.UseTicket, false)]
    [InlineData(3u, 500, TicketUse.UseTicket, true)]
    [InlineData(3u, 500, TicketUse.Ask, false)]
    [InlineData(3u, 500, TicketUse.PayGil, false)]
    // The game uses one from the allowance on.
    [InlineData(4u, 499, TicketUse.UseTicket, false)]
    [InlineData(4u, 500, TicketUse.PayGil, true)]
    [InlineData(4u, 501, TicketUse.Ask, true)]
    // The setting couldn't be read, or is one this build doesn't know: gil.
    [InlineData(null, 500, TicketUse.UseTicket, false)]
    [InlineData(5u, 500, TicketUse.UseTicket, false)]
    public void ATicketIsCertainToPayWhereTheGameTakesOneWithoutAskingOrProvenanceAnswersYes(uint? setting, long price, TicketUse answer, bool certain)
    {
        Assert.Equal(certain, new TeleportPayment(Tickets: 1, setting, Allowance: 500, answer).ByTicket(price));
        // Without a ticket it is gil, whatever is set.
        Assert.False(new TeleportPayment(Tickets: 0, setting, Allowance: 500, answer).ByTicket(price));
    }

    [Theory]
    // The game asks and the bags hold the 300 gil: a No pays them. Without them only the ticket can pay.
    [InlineData(1, 0u, 300, TicketUse.Ask, 300, false)]
    [InlineData(1, 0u, 300, TicketUse.Ask, 299, true)]
    [InlineData(1, 3u, 600, TicketUse.Ask, 599, true)]
    // Below the allowance the game doesn't ask, and with "Pay gil" Provenance says No: the teleport is refused for want of gil.
    [InlineData(1, 3u, 300, TicketUse.Ask, 299, false)]
    [InlineData(1, 0u, 300, TicketUse.PayGil, 299, false)]
    [InlineData(1, 2u, 300, TicketUse.Ask, 299, false)]
    [InlineData(0, 0u, 300, TicketUse.Ask, 299, false)]
    // A ticket pays for certain: the bags don't matter.
    [InlineData(1, 1u, 300, TicketUse.Ask, 5000, true)]
    // So does "Use a ticket" where the game asks, but not below the allowance, where it takes gil without asking.
    [InlineData(1, 0u, 300, TicketUse.UseTicket, 300, true)]
    [InlineData(1, 3u, 300, TicketUse.UseTicket, 299, false)]
    [InlineData(1, 0u, 300, TicketUse.UseTicket, 299, true)]
    public void NoGilCanGoWhereATicketIsCertainOrTheGameAsksAndTheBagsDontHoldThePrice(int tickets, uint? setting, long price, TicketUse answer, long inBags, bool noGil)
        => Assert.Equal(noGil, new TeleportPayment(tickets, setting, Allowance: 500, answer).NoGil(price, inBags));

    [Theory]
    // The bags hold the 300 gil.
    [InlineData(0, 2u, TicketUse.PayGil, 300, true)]
    [InlineData(0, 2u, TicketUse.PayGil, 299, false)]
    // They don't, but a ticket pays: the game takes one without asking, or asks and may be told so.
    [InlineData(1, 1u, TicketUse.PayGil, 0, true)]
    [InlineData(1, 0u, TicketUse.Ask, 0, true)]
    [InlineData(1, 0u, TicketUse.PayGil, 299, false)]
    [InlineData(1, 2u, TicketUse.UseTicket, 299, false)]
    [InlineData(0, 1u, TicketUse.UseTicket, 299, false)]
    public void ATeleportCanBePaidWithTheGilInTheBagsOrATicket(int tickets, uint setting, TicketUse answer, long inBags, bool can)
        => Assert.Equal(can, new TeleportPayment(tickets, setting, Allowance: 500, answer).CanPay(300, inBags));
}
