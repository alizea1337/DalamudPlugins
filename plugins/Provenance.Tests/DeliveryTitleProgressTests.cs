using System;
using Provenance.Modules.Deliveries.Logic;
using Xunit;

namespace Provenance.Tests;

public class DeliveryTitleProgressTests
{
    private const uint Zhloe = 1784;
    private const uint AuntTii = 3996;
    private static DeliveryTitleSample Client(uint id = Zhloe, int used = 0, bool complete = false) => new(id, 150, used, complete);

    [Fact]
    public void ReadsOnlyTheRequestedAchievementAndDistinguishesZeroFromUnknown()
    {
        var progress = new DeliveryTitleProgress();
        var clients = new[] { Client(), Client(AuntTii) };
        Assert.Equal(Zhloe, progress.Poll(1, 10, 0, clients));
        Assert.True(progress.Reading);
        Assert.Null(progress.Count(Zhloe));
        progress.Poll(1, 10, 100, clients, new(AuntTii, 149, 150));
        Assert.Null(progress.Count(AuntTii));
        progress.Poll(1, 10, 200, clients, new(Zhloe, 0, 150));
        Assert.Equal(0, progress.Count(Zhloe));
        Assert.Null(progress.Count(AuntTii));
        Assert.Equal(AuntTii, progress.Poll(1, 10, 400, clients));
    }

    [Fact]
    public void AnAlreadyLoadedSlotNeedsAFreshResponse()
    {
        var progress = new DeliveryTitleProgress();
        var clients = new[] { Client() };
        var stale = new DeliveryTitleResult(Zhloe, 22, 150);
        Assert.Equal(Zhloe, progress.Poll(1, 10, 0, clients, stale));
        progress.Poll(1, 10, 100, clients, stale);
        Assert.Null(progress.Count(Zhloe));
        progress.Poll(1, 10, 120, clients, stale, requestsBlocked: true);
        progress.Poll(1, 10, 140, clients, stale);
        Assert.Null(progress.Count(Zhloe));
        progress.SawRequestStart();
        progress.Poll(1, 10, 200, clients, stale);
        Assert.Equal(22, progress.Count(Zhloe));
    }

    [Fact]
    public void AHandInWhileTheFirstRequestIsInFlightInvalidatesItsReply()
    {
        var progress = new DeliveryTitleProgress();
        progress.Poll(1, 10, 0, new[] { Client(used: 2) });
        var changed = new[] { Client(used: 3) };
        progress.Poll(1, 10, 100, changed, new(Zhloe, 148, 150));
        Assert.Null(progress.Count(Zhloe));
        Assert.Equal(Zhloe, progress.Poll(1, 10, 400, changed));
        progress.Poll(1, 10, 500, changed, new(Zhloe, 149, 150));
        Assert.Equal(149, progress.Count(Zhloe));
    }

    [Fact]
    public void AConfirmedHandInWaitsForTheActualCreditEvenWhenTheObserverSawItFirst()
    {
        var progress = new DeliveryTitleProgress();
        var clients = new[] { Client(used: 1) };
        progress.Poll(1, 10, 0, clients);
        progress.Poll(1, 10, 100, clients, new(Zhloe, 147, 150));
        var after = new[] { Client(used: 2) };
        progress.Poll(1, 10, 200, after);
        progress.Confirm(1, 10, Zhloe, 1, 2);
        Assert.Null(progress.Count(Zhloe));
        Assert.Equal(Zhloe, progress.Poll(1, 10, 400, after));
        progress.Poll(1, 10, 500, after, new(Zhloe, 147, 150));
        Assert.Null(progress.Count(Zhloe));
        Assert.Null(progress.Poll(1, 10, 800, after));
        Assert.True(progress.Reading);
        Assert.Equal(Zhloe, progress.Poll(1, 10, 1600, after));
        progress.Poll(1, 10, 1700, after, new(Zhloe, 150, 150));
        progress.Confirm(1, 10, Zhloe, 1, 2);
        Assert.Equal(150, progress.Count(Zhloe));
    }

    [Fact]
    public void CompletionIsEnoughWithoutARequestAndReturnedCountsAreClamped()
    {
        var progress = new DeliveryTitleProgress();
        var clients = new[] { Client(complete: true), Client(AuntTii) };
        Assert.Equal(AuntTii, progress.Poll(1, 10, 0, clients));
        Assert.Equal(150, progress.Count(Zhloe));
        progress.Poll(1, 10, 50, clients, new(AuntTii, 164, 150));
        Assert.Equal(150, progress.Count(AuntTii));
        Assert.False(progress.Reading);
    }

    [Fact]
    public void AnUnexpectedMaximumDoesNotAuthoriseAnAllowance()
    {
        var progress = new DeliveryTitleProgress();
        var clients = new[] { Client(used: 3) };
        progress.Poll(1, 10, 0, clients);
        progress.Poll(1, 10, 100, clients, new(Zhloe, 3, 100));
        Assert.Null(progress.Count(Zhloe));
    }

    [Fact]
    public void AChangeOfWeekPlayerOrSelectionCannotKeepAnOldCount()
    {
        var progress = new DeliveryTitleProgress();
        var clients = new[] { Client(used: 2) };
        progress.Poll(1, 10, 0, clients);
        progress.Poll(1, 10, 100, clients, new(Zhloe, 100, 150));
        Assert.Null(progress.ForHandIn(1, 11, Client(used: 0)));
        Assert.Null(progress.ForHandIn(2, 10, Client()));
        progress.Poll(2, 10, 200, clients, new(Zhloe, 100, 150), requestInFlight: true);
        Assert.Null(progress.Count(Zhloe));
        progress.Poll(2, 11, 1000, clients);
        progress.Poll(2, 11, 1100, clients, new(Zhloe, 19, 150));
        Assert.Equal(19, progress.ForHandIn(2, 11, Client(used: 2)));
        Assert.Null(progress.ForHandIn(2, 11, Client(used: 3)));
        progress.Poll(2, 11, 1200, Array.Empty<DeliveryTitleSample>());
        Assert.Null(progress.Count(Zhloe));
    }

    [Fact]
    public void ThePlayersWindowAndOutstandingGameRequestsHavePriorityAndCheckingHasABound()
    {
        var progress = new DeliveryTitleProgress();
        var clients = new[] { Client() };
        Assert.Null(progress.Poll(1, 10, 0, clients, playerViewing: true));
        Assert.Null(progress.Poll(1, 10, 100, clients, requestInFlight: true));
        Assert.Null(progress.Poll(1, 10, 46000, clients));
        Assert.False(progress.Reading);
        progress.RetryUnavailable();
        Assert.True(progress.Reading);
        Assert.Equal(Zhloe, progress.Poll(1, 10, 47000, clients));
        Assert.Equal(Zhloe, progress.Poll(1, 10, 51000, clients));
        Assert.Null(progress.Poll(1, 10, 55000, clients));
        Assert.False(progress.Reading);
    }
}
