using System;
using System.Collections.Generic;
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
        Assert.Equal(Zhloe, progress.Poll(1, 10, 3500, after));
        progress.Poll(1, 10, 3600, after, new(Zhloe, 150, 150));
        progress.Confirm(1, 10, Zhloe, 1, 2);
        Assert.Equal(150, progress.Count(Zhloe));
    }

    [Fact]
    public void SeveralStaleRepliesAfterAHandInLeaveTimeForDelayedCredit()
    {
        var progress = new DeliveryTitleProgress();
        var before = new[] { Client(used: 1) };
        var after = new[] { Client(used: 2) };
        var old = new DeliveryTitleResult(Zhloe, 149, 150);
        progress.Poll(1, 10, 0, before);
        progress.Poll(1, 10, 100, before, old);
        progress.Confirm(1, 10, Zhloe, 1, 2);

        var replies = old;
        var requests = new List<int>();
        for (var now = 400; now <= 21000; now += 100)
        {
            if (progress.Poll(1, 10, now, after, replies) == Zhloe)
            {
                requests.Add(now);
                progress.SawRequestStart();
                if (now >= 14000) replies = new(Zhloe, 150, 150);
            }
            if (now < 14000) Assert.Null(progress.Count(Zhloe));
        }
        Assert.InRange(requests.Count, 3, 5);
        Assert.InRange(requests[^1], 14000, 18000);
        Assert.Equal(150, progress.Count(Zhloe));
        Assert.False(progress.Reading);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefreshStopsIfCreditNeverArrivesAndANewRoundRechecksOnlyTheUnknownTitle(bool slotOccupied)
    {
        var progress = new DeliveryTitleProgress();
        var other = Client(AuntTii, complete: true);
        var before = new[] { Client(used: 1), other };
        var after = new[] { Client(used: 2), other };
        var old = new DeliveryTitleResult(Zhloe, 149, 150);
        progress.Poll(1, 10, 0, before);
        progress.Poll(1, 10, 100, before, old);
        progress.Confirm(1, 10, Zhloe, 1, 2);

        var requests = 0;
        for (var now = 400; now <= 21000; now += 100)
        {
            if (progress.Poll(1, 10, now, after, old, requestInFlight: slotOccupied) is { } id)
            {
                Assert.Equal(Zhloe, id);
                ++requests;
                progress.SawRequestStart();
            }
        }
        Assert.Equal(slotOccupied ? 0 : 4, requests);
        Assert.Null(progress.Count(Zhloe));
        Assert.False(progress.Reading);

        progress.RetryUnavailable();
        Assert.True(progress.Reading);
        Assert.Equal(150, progress.Count(AuntTii));
        Assert.Equal(Zhloe, progress.Poll(1, 10, 22000, after, old));
        progress.SawRequestStart();
        progress.Poll(1, 10, 22100, after, old);
        Assert.Null(progress.Count(Zhloe));
        Assert.Equal(Zhloe, progress.Poll(1, 10, 25100, after, old));
        progress.SawRequestStart();
        progress.Poll(1, 10, 25200, after, new(Zhloe, 150, 150));
        Assert.Equal(150, progress.Count(Zhloe));
        Assert.False(progress.Reading);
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
