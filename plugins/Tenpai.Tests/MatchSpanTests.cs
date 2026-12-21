using TableUI.Logic;
using Xunit;

public class MatchSpanTests
{
    [Fact]
    public void AMatchStartsWhenPlayIsSeenAndEndsOnceHoweverLongTheResultStays()
    {
        var span = new MatchSpan();
        Assert.Equal(MatchStep.Started, span.Seen(false, 1000));
        Assert.Equal(MatchStep.None, span.Seen(false, 2000));
        Assert.Equal(MatchStep.Over, span.Seen(true, 3000));
        for (int i = 0; i < 50; i++) Assert.Equal(MatchStep.None, span.Seen(true, 3100 + i));
        // Back to play before the table closes is still the same, finished match.
        Assert.Equal(MatchStep.None, span.Seen(false, 9000));
        Assert.Equal(MatchStep.None, span.Seen(true, 9100));
    }

    [Fact]
    public void AResultSeenWithoutItsMatchNeverCounts()
    {
        // After a reload on the results screen the new instance saw no play.
        var span = new MatchSpan();
        Assert.Equal(MatchStep.None, span.Seen(true, 1000));
        Assert.Equal(MatchStep.None, span.Seen(true, 2000));
        Assert.Equal(MatchPhase.Idle, span.Gone());
        Assert.Null(span.Since);
    }

    [Fact]
    public void ClosingTheTableEndsTheMatchAndTheNextTableIsANewOne()
    {
        var span = new MatchSpan();
        span.Seen(false, 1000);
        Assert.Equal(1000, span.Since);
        span.Seen(true, 5000);
        Assert.Equal(MatchPhase.Over, span.Gone());
        Assert.Null(span.Since);
        Assert.Equal(MatchStep.Started, span.Seen(false, 8000));
        Assert.Equal(8000, span.Since);
        Assert.Equal(MatchPhase.Playing, span.Gone());
        Assert.Equal(MatchPhase.Idle, span.Gone());
    }

    [Fact]
    public void TheTimerStopsAtTheResult()
    {
        var span = new MatchSpan();
        span.Seen(false, 1000);
        Assert.Equal(4000, span.Elapsed(5000));
        span.Seen(true, 6000);
        Assert.Equal(5000, span.Elapsed(60000));
    }

    [Fact]
    public void AReadingCountsOnceItHoldsForASecondOrAfterFiveSecondsAtTheLatest()
    {
        var steady = new Steady<int>();
        Assert.False(steady.Settled(1, 0));
        Assert.False(steady.Settled(1, 600));
        Assert.True(steady.Settled(1, 1000));
        steady = new();
        Assert.False(steady.Settled(1, 0));
        Assert.False(steady.Settled(2, 900));
        Assert.False(steady.Settled(2, 1500));
        Assert.True(steady.Settled(2, 1900));
        steady = new();
        for (int t = 0; t < 5000; t += 500) Assert.False(steady.Settled(t, t));
        Assert.True(steady.Settled(99, 5000));
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(59_999, "0:59")]
    [InlineData(754_000, "12:34")]
    [InlineData(3_599_000, "59:59")]
    [InlineData(3_600_000, "1:00:00")]
    [InlineData(3_723_000, "1:02:03")]
    [InlineData(-5, "0:00")]
    public void TheTimerShowsMinutesAndSecondsAndHoursPastAnHour(long ms, string shown)
    {
        Assert.Equal(shown, MatchSpan.Format(ms));
    }
}
