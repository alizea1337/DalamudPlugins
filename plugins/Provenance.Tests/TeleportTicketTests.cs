using System.Collections.Generic;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Text;
using Xunit;

namespace Provenance.Tests;

public class TeleportTicketTests
{
    private static readonly IReadOnlyList<QuestionShape> Known = [QuestionShape.Of("Use ", null, " to travel for free?")];
    private const string Prompt = "Use a ticket to travel for free?";

    [Theory]
    [InlineData(0)]
    [InlineData(41)]
    public void ATeleportTheGameTookWithoutAskingIsNotWatched(uint window)
    {
        // The server may still be too busy to cast it, and the player teleports themself meanwhile: that ticket window is theirs.
        Assert.Null(TeleportTicket.For(0, asking: false, before: window, after: window));
    }

    [Fact]
    public void AQuestionTheGameHoldsIsWatchedFromTheTeleportThoughItsWindowComesFramesLater()
    {
        var request = TeleportTicket.For(0, asking: true, before: 0, after: 0)!;
        Assert.Equal(TicketStep.None, request.Observe(16, true, false, false, 0, 0, null, Known));
        Assert.Equal(TicketStep.None, request.Observe(33, true, false, false, 42, 0, null, Known)); // made, not shown yet
        Assert.False(request.Finished);
        Assert.Equal(TicketStep.Ask, request.Observe(50, true, false, false, 42, 42, Prompt, Known));
        Assert.Equal(TicketStep.Choosing, request.Observe(66, true, false, false, 42, 42, Prompt, Known));
        Assert.Equal(TicketStep.Travelling, request.Observe(500, false, false, false, 0, 0, null, Known));
    }

    [Fact]
    public void AQuestionGoneBeforeItsWindowWasSeenLeavesTheNextOneToThePlayer()
    {
        // The last ticket went, or another plugin answered at once.
        var request = TeleportTicket.For(0, asking: true, before: 0, after: 0)!;
        Assert.Equal(TicketStep.None, request.Observe(16, false, false, false, 0, 0, null, Known));
        Assert.True(request.Finished);
        Assert.Equal(TicketStep.None, request.Observe(3_000, true, false, false, 42, 42, Prompt, Known));
        Assert.False(request.OwnsTravelWindow(3_000, 42, 42));
    }

    [Fact]
    public void TheMerchantTripOnlyYieldsToItsOwnUnansweredTicket()
    {
        var request = new TeleportTicket(0, 0, 41);
        Assert.False(request.OwnsTravelWindow(50, 42, 42));
        Assert.False(request.OwnsTravelWindow(50, 41, 42));
        Assert.True(request.OwnsTravelWindow(50, 41, 41));
        Assert.Equal(TicketStep.Ask, request.Observe(100, false, false, false, 41, 41, Prompt, Known));
        Assert.True(request.OwnsTravelWindow(20_000, 41, 41));
        Assert.False(request.OwnsTravelWindow(20_000, 43, 41)); // the claimed window is no longer the current invoker
        Assert.False(request.OwnsTravelWindow(20_000, 42, 42));
        Assert.Equal(TicketStep.Travelling, request.Observe(20_100, false, false, false, 0, 0, null, Known));
        Assert.False(request.OwnsTravelWindow(20_200, 42, 42));
        Assert.False(request.OwnsTravelWindow(20_200, 41, 41));
    }

    [Fact]
    public void BeforeOwnershipAnyTicketWindowWithinTheReplyLimitIsLeftToTheTeleport()
    {
        // The invoker can lag the window by a frame or reuse the last id; the merchant trip waits rather than failing
        // with the ticket question open. Only the teleport's own text check answers it.
        var request = new TeleportTicket(0, 41, 41);
        Assert.False(request.OwnsTravelWindow(50, 0, 0));
        Assert.True(request.OwnsTravelWindow(50, 41, 41));
        Assert.True(request.OwnsTravelWindow(50, 0, 42));
        Assert.True(request.OwnsTravelWindow(14_999, 42, 42));
        Assert.False(request.OwnsTravelWindow(15_000, 42, 42));
        var ended = new TeleportTicket(0, 0, 0);
        ended.Observe(100, false, false, false, 0, 0, null, Known);
        Assert.False(ended.OwnsTravelWindow(150, 42, 42));
    }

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
    public void AnsweredTicketStopsFifteenSecondsAfterTheCastEndsWithoutALoad()
    {
        var request = new TeleportTicket(0, 0, 42);
        Assert.Equal(TicketStep.Ask, request.Observe(30, true, false, false, 42, 42, Prompt, Known));
        TicketStep Tick(long now, bool casting) => request.Observe(now, false, casting, false, 0, 0, null, Known);
        Assert.Equal(TicketStep.Travelling, Tick(50, false));
        Assert.Equal(TicketStep.Travelling, Tick(8_000, false)); // No cast seen yet.
        Assert.Equal(TicketStep.Travelling, Tick(9_000, true));
        Assert.Equal(TicketStep.Travelling, Tick(9_100, false));
        Assert.Equal(TicketStep.Travelling, Tick(9_500, true)); // A flicker is not an interruption.
        Assert.Equal(TicketStep.Travelling, Tick(15_000, false));
        Assert.Equal(TicketStep.Travelling, Tick(19_999, false));
        Assert.Equal(TicketStep.Travelling, Tick(20_000, false));
        Assert.Equal(TicketStep.Travelling, Tick(21_000, false)); // A slow server can still start the load.
        Assert.Equal(TicketStep.Travelling, Tick(29_999, false));
        Assert.Equal(TicketStep.Interrupted, Tick(30_000, false));
        Assert.True(request.Asked);
        Assert.Equal(TicketStep.Interrupted, request.Observe(30_100, true, false, false, 42, 42, Prompt, Known, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADelayedOrMissingCastKeepsTheFortyFiveSecondLimitFromTheAnswer(bool cast)
    {
        var request = new TeleportTicket(0, 0, 42);
        Assert.Equal(TicketStep.Ask, request.Observe(100, true, false, false, 42, 42, Prompt, Known));
        TicketStep Tick(long now, bool casting) => request.Observe(now, false, casting, false, 0, 0, null, Known);
        Assert.Equal(TicketStep.Travelling, Tick(5_000, false));
        Assert.Equal(TicketStep.Travelling, Tick(35_000, cast));
        Assert.Equal(TicketStep.Travelling, Tick(40_000, false));
        Assert.Equal(TicketStep.Travelling, Tick(49_999, false));
        Assert.Equal(TicketStep.Timeout, Tick(50_000, false));
        Assert.True(request.Asked);
    }

    private static TeleportTicket AnsweredByProvenance()
    {
        var request = TeleportTicket.For(0, asking: true, before: 0, after: 0)!;
        Assert.Equal(TicketStep.Ask, request.Observe(1_000, true, false, false, 42, 42, Prompt, Known, false));
        request.AnsweredForThePlayer();
        return request;
    }

    [Fact]
    public void AfterProvenancesOwnAnswerARefusalOfTheBusyServerIsTheTripsToAskAgain()
    {
        var request = AnsweredByProvenance();
        TicketStep Tick(long now, bool congested) => request.Observe(now, false, false, false, 0, 0, null, Known, congested);
        Assert.Equal(TicketStep.Travelling, Tick(1_100, false));
        Assert.Equal(TicketStep.None, Tick(2_000, true));
        Assert.True(request.Finished);
        Assert.False(request.LeftToPlayer);
    }

    [Theory]
    [InlineData(true, 6_000, 21_000)] // the cast went away at six seconds
    [InlineData(false, 1_100, 16_100)] // none came after the answer
    public void AfterProvenancesOwnAnswerATeleportThatDoesNotComeIsTheTripsToAskAgain(bool cast, long since, long given)
    {
        var request = AnsweredByProvenance();
        TicketStep Tick(long now, bool casting) => request.Observe(now, false, casting, false, 0, 0, null, Known, false);
        Assert.Equal(TicketStep.Travelling, Tick(1_100, false));
        if (cast) Assert.Equal(TicketStep.Travelling, Tick(1_500, true));
        Assert.Equal(TicketStep.Travelling, Tick(since, false));
        // The loading screen may still come: a teleport asked for again now could be paid for twice.
        Assert.Equal(TicketStep.Travelling, Tick(given - 1, false));
        Assert.Equal(TicketStep.None, Tick(given, false));
        Assert.True(request.Finished);
        Assert.False(request.LeftToPlayer);
    }

    [Fact]
    public void ARefusalFromBeforeProvenancesAnswerIsNotThisTeleports()
    {
        var request = TeleportTicket.For(0, asking: true, before: 0, after: 0)!;
        Assert.Equal(TicketStep.Ask, request.Observe(1_000, true, false, false, 42, 42, Prompt, Known, true));
        request.AnsweredForThePlayer();
        Assert.Equal(TicketStep.Travelling, request.Observe(1_100, false, false, false, 0, 0, null, Known, true));
        Assert.Equal(TicketStep.Travelling, request.Observe(6_000, false, true, false, 0, 0, null, Known, true));
        Assert.False(request.Finished);
    }

    [Fact]
    public void AQuestionProvenancesClickDidNotCloseIsThePlayers()
    {
        var request = AnsweredByProvenance();
        Assert.Equal(TicketStep.Choosing, request.Observe(1_100, true, false, false, 42, 42, Prompt, Known, false));
        Assert.Equal(TicketStep.Timeout, request.Observe(60_000, true, false, false, 42, 42, Prompt, Known, false));
        Assert.True(request.LeftToPlayer);
        // Given up on, the window is still this teleport's until someone answers it.
        Assert.True(request.OwnsTravelWindow(200_000, 42, 42));
        Assert.False(request.OwnsTravelWindow(200_000, 43, 43));
    }

    [Fact]
    public void ATripThatTakesTheTeleportOverHasAMinuteOfItsOwnForTheSameQuestion()
    {
        var request = TeleportTicket.For(0, asking: true, before: 0, after: 0)!;
        Assert.Equal(TicketStep.Ask, request.Observe(1_000, true, false, false, 42, 42, Prompt, Known, false));
        // Paused after five seconds and resumed nine minutes later.
        request.TakenOver(545_000);
        Assert.Equal(TicketStep.Choosing, request.Observe(545_100, true, false, false, 42, 42, Prompt, Known, false));
        Assert.Equal(TicketStep.Choosing, request.Observe(604_999, true, false, false, 42, 42, Prompt, Known, false));
        Assert.Equal(TicketStep.Timeout, request.Observe(605_000, true, false, false, 42, 42, Prompt, Known, false));
        Assert.True(request.LeftToPlayer);
    }

    [Fact]
    public void AQuestionProvenanceAnsweredIsNotAnsweredAgainByTheTripThatTakesItOver()
    {
        // Stopped in the very moment of the click, before the window had closed.
        var request = AnsweredByProvenance();
        request.TakenOver(1_050);
        Assert.Equal(TicketStep.Choosing, request.Observe(1_100, true, false, false, 42, 42, Prompt, Known, false));
        Assert.Equal(TicketStep.Travelling, request.Observe(1_200, false, false, false, 0, 0, null, Known, false));
        // Still Provenance's own answer: a refusal of the busy server is the trip's to ask again after.
        Assert.Equal(TicketStep.None, request.Observe(2_000, false, false, false, 0, 0, null, Known, true));
        Assert.True(request.Finished);
    }

    [Fact]
    public void AQuestionNobodyHadSeenYetIsRecognisedByTheTripThatTakesItOver()
    {
        var request = TeleportTicket.For(0, asking: true, before: 0, after: 0)!;
        Assert.Equal(TicketStep.None, request.Observe(16, true, false, false, 0, 0, null, Known, false));
        request.TakenOver(100_000);
        Assert.True(request.OwnsTravelWindow(100_010, 42, 42));
        Assert.Equal(TicketStep.Ask, request.Observe(100_020, true, false, false, 42, 42, Prompt, Known, false));
        Assert.Equal(TicketStep.Choosing, request.Observe(100_040, true, false, false, 42, 42, Prompt, Known, false));
    }

    [Fact]
    public void ATeleportStillHeldBackAfterItsTimeRanOutCanBeTakenOverAfresh()
    {
        // Its question was never recognised.
        var stale = new TeleportTicket(0, 0, 0);
        Assert.Equal(TicketStep.Stale, stale.Observe(15_000, true, false, false, 0, 0, null, Known, false));
        stale.TakenOver(60_000);
        Assert.False(stale.LeftToPlayer);
        Assert.Equal(TicketStep.None, stale.Observe(74_999, true, false, false, 0, 0, null, Known, false));
        Assert.Equal(TicketStep.Stale, stale.Observe(75_000, true, false, false, 0, 0, null, Known, false));

        // Its window was away for a moment (a cutscene) and counted as answered.
        var hidden = new TeleportTicket(0, 0, 42);
        Assert.Equal(TicketStep.Ask, hidden.Observe(100, true, false, false, 42, 42, Prompt, Known, false));
        Assert.Equal(TicketStep.Travelling, hidden.Observe(5_000, true, false, false, 42, 0, null, Known, false));
        Assert.Equal(TicketStep.Timeout, hidden.Observe(50_000, true, false, false, 42, 42, Prompt, Known, false));
        hidden.TakenOver(60_000);
        Assert.Equal(TicketStep.Choosing, hidden.Observe(60_100, true, false, false, 42, 42, Prompt, Known, false));
    }

    [Fact]
    public void StaleGameRequestIsDiagnosedBeforeAnOrdinaryRetry()
    {
        var request = new TeleportTicket(0, 0, 0);
        Assert.Equal(TicketStep.None, request.Observe(100, true, false, false, 0, 0, null, Known));
        Assert.Equal(TicketStep.Stale, request.Observe(10_000, true, false, false, 0, 0, null, Known));
    }

    [Fact]
    public void AfterAQuestionTheGameAskedOrStillHoldsNoOtherTeleportIsTried()
    {
        // Its window never came, or its text wasn't known: the game refuses every other teleport while it holds this one.
        var held = new TeleportTicket(0, 0, 0);
        held.Observe(14_999, true, false, false, 0, 0, null, Known, congested: false);
        Assert.False(held.LeftToPlayer);
        held.Observe(15_000, true, false, false, 0, 0, null, Known, congested: false);
        Assert.True(held.LeftToPlayer);

        var asked = new TeleportTicket(0, 0, 42);
        asked.Observe(100, true, false, false, 42, 42, Prompt, Known);
        Assert.True(asked.LeftToPlayer);

        var cast = new TeleportTicket(0, 0, 0);
        cast.Observe(100, false, true, false, 0, 0, null, Known);
        Assert.False(cast.LeftToPlayer);
    }

    [Fact]
    public void PendingAtTwelveSecondsStillAllowsTheServerCongestionRetry()
    {
        var request = new TeleportTicket(0, 0, 0);
        TicketStep Tick(long now, bool congested) => request.Observe(now, true, false, false, 0, 0, null, Known, congested);
        Assert.Equal(TicketStep.None, Tick(10_000, false));
        Assert.Equal(TicketStep.None, Tick(12_000, false));
        Assert.Equal(TicketStep.None, Tick(12_100, true));
        Assert.Equal(TicketStep.None, Tick(15_000, true));
        Assert.Equal(TicketStep.Stale, Tick(15_000, false));
    }

    [Fact]
    public void ARecognisedTicketStillBlocksRetriesDuringCongestion()
    {
        var request = new TeleportTicket(0, 0, 0);
        Assert.Equal(TicketStep.Ask, request.Observe(12_000, true, false, false, 42, 42, Prompt, Known, true));
        Assert.Equal(TicketStep.Choosing, request.Observe(16_000, true, false, false, 42, 42, Prompt, Known, true));
        Assert.Equal(TicketStep.Travelling, request.Observe(17_000, false, false, false, 0, 0, null, Known, true));
    }

    [Fact]
    public void DelayedOwnerCanAppearOneFrameBeforeTheQuestionIsReadable()
    {
        var request = new TeleportTicket(0, 0, 0);
        Assert.Equal(TicketStep.None, request.Observe(11_900, true, false, false, 0, 0, null, Known, false));
        Assert.Equal(TicketStep.None, request.Observe(12_000, false, false, true, 42, 42, null, Known, false));
        Assert.Equal(TicketStep.Ask, request.Observe(12_100, false, false, false, 42, 42, Prompt, Known, false));
    }

    [Theory]
    [InlineData(true, null, 10_000)]
    [InlineData(false, null, 10_000)]
    [InlineData(true, false, 15_000)]
    [InlineData(false, false, 15_000)]
    public void AQuestionWhoseYesIsStillGreyedOutIsWaitedForPastTheReplyLimit(bool asking, bool? congested, int limit)
    {
        var request = new TeleportTicket(0, 0, 42);
        // Not None: with nothing to wait for, the trip would ask for its teleport again at that very limit.
        for (var now = limit - 1_000; now < limit + 1_000; now += 100)
            Assert.Equal(TicketStep.Held, request.Observe(now, asking, false, false, 42, 42, Prompt, Known, congested, held: true));
        Assert.False(request.Asked);
        Assert.Equal(TicketStep.Ask, request.Observe(limit + 1_000, asking, false, false, 42, 42, Prompt, Known, congested));
    }

    [Fact]
    public void DelayedOwnerWithoutAMatchingPromptExpiresAtTheReplyLimit()
    {
        var request = new TeleportTicket(0, 0, 0);
        Assert.Equal(TicketStep.None, request.Observe(12_000, false, false, true, 42, 42, null, Known, false));
        Assert.Equal(TicketStep.None, request.Observe(15_000, false, false, false, 42, 42, null, Known, false));
        Assert.True(request.Finished);
        Assert.Equal(TicketStep.None, request.Observe(15_100, false, false, false, 42, 42, Prompt, Known, false));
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
