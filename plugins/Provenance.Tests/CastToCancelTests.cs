using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>A teleport the game took just before its trip was stopped: its cast comes up a moment later and is cancelled then, once.</summary>
public class CastToCancelTests
{
    private static readonly DateTime T0 = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void ACastThatComesUpAfterTheStopIsCancelledOnce()
    {
        var cast = new CastToCancel();
        cast.Asked(held: false);
        Assert.False(cast.Tick(At(0), asking: false, casting: false, loading: false));
        cast.Stop(At(0.1));
        Assert.False(cast.Tick(At(0.2), asking: false, casting: false, loading: false));
        Assert.True(cast.Tick(At(0.4), asking: false, casting: true, loading: false));
        // The cancel takes a moment, and the player may cast again: neither is touched.
        Assert.False(cast.Tick(At(0.5), asking: false, casting: true, loading: false));
        Assert.False(cast.Tick(At(1), asking: false, casting: false, loading: false));
        Assert.False(cast.Tick(At(1.5), asking: false, casting: true, loading: false));
    }

    [Fact]
    public void ACastTwoSecondsAfterTheStopIsThePlayersOwn()
    {
        var cast = new CastToCancel();
        cast.Asked(held: false);
        cast.Stop(At(0));
        Assert.False(cast.Tick(At(1.9), asking: false, casting: false, loading: false));
        Assert.False(cast.Tick(At(2.1), asking: false, casting: true, loading: false));
    }

    [Fact]
    public void WithoutATeleportStillToBeCastTheStopCancelsNothingLater()
    {
        // No teleport was asked for (a walk was stopped).
        var cast = new CastToCancel();
        cast.Stop(At(0));
        Assert.False(cast.Tick(At(0.2), asking: false, casting: true, loading: false));
        // The trip's cast had already come up, and was broken off by moving, when the trip was stopped.
        cast.Asked(held: false);
        Assert.False(cast.Tick(At(10), asking: false, casting: true, loading: false));
        Assert.False(cast.Tick(At(11), asking: false, casting: false, loading: false));
        cast.Stop(At(11.5));
        Assert.False(cast.Tick(At(12), asking: false, casting: true, loading: false));
    }

    [Fact]
    public void OnlyTheCastOfTheTripsOwnTeleportIsItsToStop()
    {
        var cast = new CastToCancel();
        cast.Asked(held: false);
        Assert.True(cast.Ours); // the cast can be up a frame before it is seen here
        cast.Tick(At(0.4), asking: false, casting: true, loading: false);
        Assert.True(cast.Ours);

        // Broken off by moving. The player teleports, by the game's own menu or by /prov tp, before the trip tries again.
        cast.Tick(At(2), asking: false, casting: false, loading: false);
        cast.Tick(At(3), asking: false, casting: true, loading: false);
        Assert.False(cast.Ours);
        cast.Tick(At(5), asking: false, casting: false, loading: false);
        cast.Asked(held: false);
        cast.Keep();
        Assert.False(cast.Ours);
        cast.Tick(At(6), asking: false, casting: true, loading: false);
        Assert.False(cast.Ours);
    }

    [Fact]
    public void ATeleportHeldBackByTheTicketQuestionIsCancelledWheneverThePlayerAnswers()
    {
        var cast = new CastToCancel();
        cast.Asked(held: true);
        Assert.False(cast.Tick(At(0), asking: true, casting: false, loading: false));
        Assert.True(cast.Held);
        cast.Stop(At(1));
        Assert.False(cast.Held);
        // The window is the player's, for as long as they like and over a loading screen.
        for (var t = 1; t < 30; t++) Assert.False(cast.Tick(At(t), asking: true, casting: false, loading: t is 10 or 11));
        Assert.False(cast.Tick(At(30), asking: false, casting: false, loading: false));
        Assert.True(cast.Tick(At(30.5), asking: false, casting: true, loading: false));
        Assert.False(cast.Tick(At(31), asking: false, casting: true, loading: false));
    }

    [Fact]
    public void AStoppedTeleportStillHeldBackIsTakenOverByATripThere()
    {
        // An order run hands its trip over to the gatherer, or the player pauses and resumes, with the ticket question open.
        var cast = new CastToCancel();
        cast.Asked(held: true, (8, 0));
        cast.Stop(At(1));
        Assert.False(cast.Tick(At(1), asking: true, casting: false, loading: false));
        Assert.True(cast.TakeOver((8, 0)));
        Assert.True(cast.Held);
        Assert.False(cast.Tick(At(20), asking: true, casting: false, loading: false));
        Assert.False(cast.Tick(At(30), asking: false, casting: false, loading: false));
        Assert.False(cast.Tick(At(30.5), asking: false, casting: true, loading: false));
    }

    [Theory]
    [InlineData(10)] // stopped by the player
    [InlineData(61)] // ended by itself: its minute for the question ran out
    public void ATakenOverTeleportIsCancelledOnceItsNewTripIsOverToo(double over)
    {
        var cast = new CastToCancel();
        cast.Asked(held: true, (8, 0));
        cast.Stop(At(1));
        Assert.True(cast.TakeOver((8, 0)));
        Assert.True(cast.Stop(At(over)));
        Assert.False(cast.Tick(At(over + 10), asking: true, casting: false, loading: false));
        Assert.False(cast.Tick(At(over + 10.1), asking: false, casting: false, loading: false));
        Assert.True(cast.Tick(At(over + 11), asking: false, casting: true, loading: false));
    }

    [Fact]
    public void ATeleportThePlayerAskedForThemselfOutlivesTheTripThatTookItOver()
    {
        var cast = new CastToCancel();
        cast.Asked(held: true, (8, 0));
        cast.Keep();
        Assert.True(cast.TakeOver((8, 0)));
        Assert.False(cast.Stop(At(10)));
        Assert.True(cast.Held);
        Assert.False(cast.Tick(At(20), asking: true, casting: false, loading: false));
        Assert.False(cast.Tick(At(20.5), asking: false, casting: true, loading: false));
        // The next teleport is a trip's own again.
        cast.Asked(held: true, (8, 0));
        Assert.True(cast.Stop(At(40)));
    }

    [Theory]
    [InlineData(9, 0)] // another aetheryte
    [InlineData(8, 1)] // the same id, another estate
    public void ATripToAnywhereElseLeavesTheHeldTeleportStopped(uint aetheryte, byte subIndex)
    {
        var cast = new CastToCancel();
        cast.Asked(held: true, (8, 0));
        cast.Stop(At(1));
        Assert.False(cast.Holds((aetheryte, subIndex)));
        Assert.False(cast.TakeOver((aetheryte, subIndex)));
        Assert.False(cast.Tick(At(20), asking: true, casting: false, loading: false));
        Assert.True(cast.Tick(At(20.5), asking: false, casting: true, loading: false));
    }

    [Fact]
    public void AnsweredOrNeverHeldBackATeleportIsNotTakenOver()
    {
        var cast = new CastToCancel();
        cast.Asked(held: false, (8, 0));
        Assert.False(cast.TakeOver((8, 0)));
        cast.Asked(held: true, (8, 0));
        Assert.True(cast.Holds((8, 0)));
        cast.Stop(At(1));
        Assert.False(cast.Tick(At(5), asking: false, casting: false, loading: false));
        Assert.False(cast.Holds((8, 0)));
        Assert.False(cast.TakeOver((8, 0)));
        Assert.False(cast.Tick(At(5.1), asking: false, casting: false, loading: true));
    }

    [Fact]
    public void AnAnswerThatBringsNoCastLeavesThePlayersNextTeleportAlone()
    {
        var cast = new CastToCancel();
        cast.Asked(held: true);
        cast.Stop(At(0));
        Assert.False(cast.Tick(At(9), asking: true, casting: false, loading: false));
        Assert.False(cast.Tick(At(10), asking: false, casting: false, loading: false));
        // The player's own teleport, asked about in its turn.
        Assert.False(cast.Tick(At(12), asking: true, casting: false, loading: false));
        Assert.False(cast.Tick(At(14), asking: false, casting: true, loading: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACastUnderWayIsNoLongerHeldBackWhateverTheGameSaysOfAQuestion(bool stopped)
    {
        // The game's flag is read by its place in memory: should an update move it, a stop still cancels the cast.
        var cast = new CastToCancel();
        cast.Asked(held: true);
        if (stopped) cast.Stop(At(0));
        Assert.Equal(stopped, cast.Tick(At(0.4), asking: true, casting: true, loading: false));
        Assert.False(cast.Held);
    }

    [Fact]
    public void AQuestionThatIsNotTheTripsIsNotHeldAgainstIt()
    {
        // The server was too busy to cast the trip's teleport, and the player teleports themself: that question is theirs.
        var cast = new CastToCancel();
        cast.Asked(held: false);
        Assert.False(cast.Tick(At(5), asking: true, casting: false, loading: false));
        Assert.False(cast.Held);
        cast.Stop(At(6));
        Assert.False(cast.Tick(At(20), asking: false, casting: true, loading: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AQuestionOfThePlayersOwnTeleportEndsTheWaitForTheTrips(bool stoppedBeforeTheAnswer)
    {
        // The game took the trip's teleport and never cast it; the player teleports from the game's menu before the trip asks again.
        var cast = new CastToCancel();
        cast.Asked(held: false);
        Assert.False(cast.Tick(At(0.1), asking: false, casting: false, loading: false));
        Assert.False(cast.Tick(At(5), asking: true, casting: false, loading: false));
        if (stoppedBeforeTheAnswer) Assert.False(cast.Stop(At(5.5)));
        Assert.False(cast.Tick(At(6), asking: false, casting: true, loading: false));
        Assert.False(cast.Ours);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(6, false)]
    public void ACastLongAfterTheTeleportWasTakenIsNotTheTrips(double at, bool ours)
    {
        var cast = new CastToCancel();
        cast.Asked(held: false);
        cast.Tick(At(0), asking: false, casting: false, loading: false);
        cast.Tick(At(at), asking: false, casting: true, loading: false);
        Assert.Equal(ours, cast.Ours);
    }

    [Fact]
    public void TheCastAfterAnAnswerHasThreeSecondsToComeUp()
    {
        foreach (var (at, cancelled) in new[] { (32.9, true), (33.5, false) })
        {
            var cast = new CastToCancel();
            cast.Asked(held: true);
            cast.Stop(At(1));
            Assert.False(cast.Tick(At(30), asking: true, casting: false, loading: false));
            Assert.False(cast.Tick(At(30.1), asking: false, casting: false, loading: false));
            Assert.Equal(cancelled, cast.Tick(At(at), asking: false, casting: true, loading: false));
        }
    }

    [Fact]
    public void AHeldTeleportIsUnwantedOnlyOnceItsTripIsStopped()
    {
        var cast = new CastToCancel();
        cast.Asked(held: true, to: (8, 0));
        Assert.False(cast.Unwanted);
        cast.Stop(At(1));
        Assert.True(cast.Unwanted);
        // Taken over by another trip; stopped again; answered.
        Assert.True(cast.TakeOver((8, 0)));
        Assert.False(cast.Unwanted);
        cast.Stop(At(2));
        cast.Tick(At(3), asking: false, casting: false, loading: false);
        Assert.False(cast.Unwanted);
        // The player's own isn't cancelled by anyone.
        cast.Asked(held: true, to: (8, 0));
        cast.Keep();
        cast.Stop(At(4));
        Assert.False(cast.Unwanted);
    }

    [Fact]
    public void ANewTeleportOrALoadingScreenTakesTheStopBack()
    {
        // Another trip starts at once: its teleport is wanted.
        var cast = new CastToCancel();
        cast.Asked(held: false);
        cast.Stop(At(0));
        cast.Asked(held: false);
        Assert.False(cast.Tick(At(0.3), asking: false, casting: true, loading: false));
        // Past the cast nothing undoes a teleport; what is cast on the other side is the player's.
        cast.Asked(held: false);
        cast.Stop(At(10));
        Assert.False(cast.Tick(At(10.5), asking: false, casting: false, loading: true));
        Assert.False(cast.Tick(At(11), asking: false, casting: true, loading: false));
    }
}
