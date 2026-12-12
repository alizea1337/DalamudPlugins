using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class CongestionRetryTests
{
    [Fact]
    public void ThreeRefusalsAreRetriedFiveSecondsApartThenTheFourthGivesUp()
    {
        var retry = new CongestionRetry();
        var first = retry.Seen(100);
        Assert.Equal(new CongestionAnswer(CongestionAction.Retry, 105, 1), first);
        Assert.Equal(new CongestionAnswer(CongestionAction.Retry, 120, 2), retry.Seen(115));
        Assert.Equal(new CongestionAnswer(CongestionAction.Retry, 140, 3), retry.Seen(135));
        Assert.Equal(CongestionAction.GiveUp, retry.Seen(155).Action);
        // Once given up it stays given up.
        Assert.Equal(CongestionAction.GiveUp, retry.Seen(300).Action);
    }

    [Fact]
    public void TheSameMessageSeenAgainBeforeTheRetryIsOnlyOneTry()
    {
        var retry = new CongestionRetry();
        Assert.Equal(1, retry.Seen(10).Try);
        var again = retry.Seen(12);
        Assert.Equal(new CongestionAnswer(CongestionAction.Retry, 15, 1), again);
        Assert.Equal(2, retry.Seen(16).Try);
    }

    [Fact]
    public void AnArrivalResetsTheTries()
    {
        var retry = new CongestionRetry();
        retry.Seen(0);
        retry.Seen(10);
        retry.Seen(20);
        retry.Reset();
        Assert.Equal(new CongestionAnswer(CongestionAction.Retry, 105, 1), retry.Seen(100));
    }

    [Fact]
    public void TheBoundsAreFiniteAndSmall()
    {
        Assert.Equal(3, CongestionRetry.Tries);
        Assert.Equal(5, CongestionRetry.Spacing);
    }
}
