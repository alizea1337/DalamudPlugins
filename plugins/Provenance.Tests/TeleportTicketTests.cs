using System.Collections.Generic;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Text;
using Xunit;

namespace Provenance.Tests;

public class TeleportTicketTests
{
    private static readonly IReadOnlyList<QuestionShape> Known = [QuestionShape.Of("Use ", null, " to travel for free?")];
    private const string Prompt = "Use a ticket to travel for free?";

    [Fact]
    public void OneQuestionForAnAcceptedRequestAndNoRepeatedAsk()
    {
        var request = new TeleportTicket(0, 0, 42);
        Assert.Equal(TicketStep.Ask, request.Observe(100, false, false, false, 42, 42, Prompt, Known));
        Assert.Equal(TicketStep.Choosing, request.Observe(20_000, false, false, false, 42, 42, Prompt, Known));
        Assert.Equal(TicketStep.Timeout, request.Observe(60_100, false, false, false, 42, 42, Prompt, Known));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, Prompt)]
    [InlineData(42, 42, 42, 42, Prompt)]
    [InlineData(0, 41, 42, 42, Prompt)]
    [InlineData(0, 42, 42, 41, Prompt)]
    [InlineData(0, 42, 42, 42, "Accept a Teleport invitation?")]
    [InlineData(0, 42, 42, 42, null)]
    public void NoGuessingFromTextAloneOrFromAnIdAlone(uint previous, uint issued, uint invoker, uint dialog, string? text)
    {
        var request = new TeleportTicket(0, previous, issued);
        Assert.Equal(TicketStep.None, request.Observe(100, false, false, false, invoker, dialog, text, Known));
    }

    [Fact]
    public void HandlesDelayedInvokerWhileStillPendingAndWaitsForScene()
    {
        var request = new TeleportTicket(0, 0, 0);
        Assert.Equal(TicketStep.None, request.Observe(50, true, false, false, 0, 0, null, Known));
        Assert.Equal(TicketStep.None, request.Observe(100, true, false, true, 42, 42, Prompt, Known));
        var german = QuestionShape.FromMacro("<head(<denoun(Item,1,lnum1)>)> (Anzahl: <num(lnum2)>) verwenden?");
        Assert.Equal(TicketStep.Ask, request.Observe(150, false, false, false, 42, 42, "Ticket (Anzahl: 9) verwenden?", [german]));
    }

    [Fact]
    public void AnUnrelatedPromptAfterPendingEndsOrCastingStartsCannotBecomeOurs()
    {
        foreach (var casting in new[] { false, true })
        {
            var request = new TeleportTicket(0, 0, 0);
            Assert.Equal(TicketStep.None, request.Observe(50, casting, casting, false, 0, 0, null, Known));
            Assert.Equal(TicketStep.None, request.Observe(100, true, false, false, 42, 42, Prompt, Known));
        }
    }

    [Fact]
    public void ClosingThePromptAllowsTimeForOneCastButCannotCauseAnotherRequest()
    {
        var request = new TeleportTicket(0, 0, 42);
        Assert.Equal(TicketStep.Ask, request.Observe(50, false, false, false, 42, 42, Prompt, Known));
        Assert.Equal(TicketStep.Travelling, request.Observe(40_000, false, false, false, 0, 0, null, Known));
        Assert.Equal(TicketStep.Travelling, request.Observe(48_000, false, true, false, 0, 0, null, Known));
        Assert.Equal(TicketStep.Travelling, request.Observe(52_000, false, false, false, 0, 0, null, Known));
        Assert.Equal(TicketStep.Timeout, request.Observe(90_000, false, false, false, 42, 42, Prompt, Known));
    }

    [Fact]
    public void StaleGameRequestIsDiagnosedBeforeAnOrdinaryRetry()
    {
        var request = new TeleportTicket(0, 0, 0);
        Assert.Equal(TicketStep.None, request.Observe(100, true, false, false, 0, 0, null, Known));
        Assert.Equal(TicketStep.Stale, request.Observe(10_000, true, false, false, 0, 0, null, Known));
    }

    [Fact]
    public void TheFirstNewIdCanArriveOnTheFrameTheServerClearsPending()
    {
        var request = new TeleportTicket(0, 0, 0);
        Assert.Equal(TicketStep.None, request.Observe(10, true, false, false, 0, 0, null, Known));
        Assert.Equal(TicketStep.Ask, request.Observe(30, false, false, false, 42, 42, Prompt, Known));
    }

    [Fact]
    public void AStartedCastCannotBecomeASecondPrompt()
    {
        var request = new TeleportTicket(0, 0, 42);
        Assert.Equal(TicketStep.None, request.Observe(5, false, true, false, 42, 42, Prompt, Known));
        Assert.True(request.Finished);
        Assert.Equal(TicketStep.None, request.Observe(10, false, false, false, 42, 42, Prompt, Known));
    }
}
