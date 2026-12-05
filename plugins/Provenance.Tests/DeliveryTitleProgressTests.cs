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
    public void Confirmed_progress_survives_an_unavailable_stretch_for_the_same_character_and_week()
    {
        var observations = new DeliveryTitleObservations();
        var progress = new DeliveryTitleProgress();
        var client = Client(used: 2);
        Assert.True(observations.ObserveAvailability(1, available: true));
        observations.Bind(1, 10);
        Assert.Equal(Zhloe, progress.Poll(1, 10, 0, [client]));
        var reply = new DeliveryTitleResult(Zhloe, 37, 150);
        Assert.Null(progress.Poll(1, 10, 100, [client], reply));
        Assert.Equal(37, progress.Count(Zhloe));
        observations.Viewed(null, false);
        Assert.Equal(reply, observations.Viewed(reply, true));

        Assert.False(observations.ObserveAvailability(1, available: false));
        Assert.False(observations.ObserveAvailability(null, available: false));
        Assert.False(observations.ObserveAvailability(1, available: true));
        observations.Bind(1, 10);
        Assert.Null(observations.Viewed(reply, true));
        Assert.Equal(37, progress.ForHandIn(1, 10, client));
        Assert.Null(progress.Poll(1, 10, 12000, [client]));
        Assert.Equal(37, progress.Count(Zhloe));
        Assert.True(observations.ObserveAvailability(0, available: false));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void A_hand_in_only_schedules_a_refresh_while_tracking_or_running(bool tracking, bool running, bool expected)
    {
        var observations = new DeliveryTitleObservations();
        observations.Bind(1, 10);
        var activity = new DeliveryTitleActivity(tracking, running);
        var active = activity.MayRequest;
        observations.ObserveUse(Zhloe, 2, null, 150, 100, active);
        observations.ObserveUse(Zhloe, 3, null, 150, 200, active);
        Assert.False(observations.RefreshDue(Zhloe, 201));
        Assert.Equal(expected, observations.RefreshDue(Zhloe, 15200));
        Assert.Equal(1, observations.Minimum(Zhloe));
        var sample = activity.Select(Client(used: 3), leftOut: true, observations.RefreshDue(Zhloe, 15200), pendingId: null);
        var request = new DeliveryTitleProgress().Poll(1, 10, 15200, sample is { } s ? [s with { Minimum = 1 }] : []);
        Assert.Equal(expected ? Zhloe : (uint?)null, request);
    }

    [Fact]
    public void An_idle_hand_in_rejects_stale_viewed_progress_and_does_not_rearm_when_a_run_starts()
    {
        var o = new DeliveryTitleObservations();
        o.Bind(1, 10);
        o.ObserveUse(Zhloe, 0, 37, 150, 100, false);
        o.Viewed(null, false);
        o.ObserveUse(Zhloe, 1, 37, 150, 200, false);
        Assert.False(o.RefreshDue(Zhloe, 30000));
        Assert.Null(DeliveryTitleObservations.ViewedCount(o.Viewed(new(Zhloe, 37, 150), true), Zhloe, 150, o.Minimum(Zhloe)));
        o.ObserveUse(Zhloe, 1, 37, 150, 31000, true);
        Assert.False(o.RefreshDue(Zhloe, 31000));
        var count = DeliveryTitleObservations.ViewedCount(o.Viewed(new(Zhloe, 38, 150), true), Zhloe, 150, o.Minimum(Zhloe));
        var history = new DeliveryTitleHistory();
        Assert.True(history.Remember(1, 1, count, null));
        Assert.Equal(38, history.For(1, 1)!.Count);
    }

    [Fact]
    public void Going_idle_can_finish_the_pending_request_without_starting_another()
    {
        var progress = new DeliveryTitleProgress();
        var client = Client() with { Minimum = 37 };
        Assert.Equal(Zhloe, progress.Poll(1, 10, 0, [client, Client(AuntTii)]));
        Assert.Equal(Zhloe, progress.PendingId);
        var idle = new DeliveryTitleActivity(false, false);
        var selected = idle.Select(client, false, false, progress.PendingId);
        Assert.Null(idle.Select(Client(AuntTii), false, false, progress.PendingId));
        Assert.Null(progress.Poll(1, 10, 500, [selected!.Value], new(Zhloe, 37, 150), requestsBlocked: !idle.MayRequest));
        Assert.Null(progress.PendingId);
        var history = new DeliveryTitleHistory();
        Assert.True(history.Remember(1, 1, progress.Count(Zhloe), null));
        Assert.Equal(37, history.For(1, 1)!.Count);
        Assert.Null(progress.Poll(1, 10, 1000, []));
        Assert.False(progress.Reading);
    }

    [Fact]
    public void A_pending_reply_for_a_client_no_longer_selected_cannot_trigger_a_retry()
    {
        var progress = new DeliveryTitleProgress();
        Assert.Equal(Zhloe, progress.Poll(1, 10, 0, [Client()]));
        var tracking = new DeliveryTitleActivity(true, false);
        var replyOnly = tracking.Select(Client(), leftOut: true, refresh: false, progress.PendingId);
        Assert.Null(progress.Poll(1, 10, 3000, [replyOnly!.Value]));
        Assert.Null(progress.PendingId);
    }

    [Fact]
    public void ARefreshOutsideAnAchievementRunWaitsForAtLeastThePreviouslyConfirmedCountPlusOne()
    {
        var progress = new DeliveryTitleProgress();
        var clients = new[] { Client(used: 2) with { Minimum = 38, AwaitingCredit = true } };
        Assert.Equal(Zhloe, progress.Poll(1, 10, 0, clients));
        progress.Poll(1, 10, 100, clients, new(Zhloe, 37, 150));
        Assert.Null(progress.ForHandIn(1, 10, clients[0]));
        Assert.Equal(Zhloe, progress.Poll(1, 10, 3100, clients));
        progress.Poll(1, 10, 3200, clients, new(Zhloe, 38, 150));
        Assert.Equal(38, progress.Count(Zhloe));
    }

    [Fact]
    public void ManualHandInsScheduleOnlyThatClientOnceAndDoNotCrossWeeksOrCharacters()
    {
        var observations = new DeliveryTitleObservations();
        observations.Bind(1, 10);
        observations.ObserveUse(Zhloe, 3, 37, 150, 100, mayRequest: true);
        Assert.False(observations.RefreshDue(Zhloe, 100));
        observations.ObserveUse(Zhloe, 4, 37, 150, 200, mayRequest: true);
        observations.ObserveUse(Zhloe, 4, 37, 150, 300, mayRequest: true);
        Assert.True(observations.RefreshDue(Zhloe, 300));
        Assert.Equal(38, observations.Minimum(Zhloe));
        Assert.False(observations.RefreshDue(AuntTii, 300));
        observations.ObserveUse(Zhloe, 3, 37, 150, 350, mayRequest: true);
        observations.ObserveUse(Zhloe, 4, 37, 150, 400, mayRequest: true);
        Assert.Equal(38, observations.Minimum(Zhloe));
        observations.Accept(Zhloe, 37);
        Assert.True(observations.RefreshDue(Zhloe, 500));
        observations.Accept(Zhloe, 38);
        Assert.False(observations.RefreshDue(Zhloe, 500));
        observations.Bind(1, 11);
        observations.ObserveUse(Zhloe, 0, 38, 150, 600, mayRequest: true);
        Assert.False(observations.RefreshDue(Zhloe, 600));
        observations.Bind(2, 11);
        observations.ObserveUse(Zhloe, 5, null, 150, 700, mayRequest: true);
        Assert.False(observations.RefreshDue(Zhloe, 700));
        observations.ObserveUse(Zhloe, 6, null, 150, 750, mayRequest: true);
        Assert.False(observations.RefreshDue(Zhloe, 750));
        Assert.True(observations.RefreshDue(Zhloe, 16000));
        Assert.False(observations.RefreshDue(Zhloe, 30000));
    }

    [Fact]
    public void AnOpenedAchievementMustBeFreshForThisCharacterAndMatchTheRequestedTitle()
    {
        var observations = new DeliveryTitleObservations();
        var stale = new DeliveryTitleResult(Zhloe, 37, 150);
        observations.Bind(1, 10);
        Assert.Null(observations.Viewed(stale, true));
        Assert.Null(observations.Viewed(stale, true));
        Assert.Null(observations.Viewed(null, true));
        Assert.Equal(stale, observations.Viewed(stale, true));
        Assert.Equal(stale, observations.Viewed(stale, true));
        Assert.Null(observations.Viewed(stale, false));
        observations.Bind(2, 10);
        Assert.Null(observations.Viewed(stale, true));
    }

    [Fact]
    public void AStoredFloorDoesNotShortenTheNormalRequestWindowOnLogin()
    {
        var progress = new DeliveryTitleProgress();
        var clients = new[] { Client() with { Minimum = 37 } };
        Assert.Null(progress.Poll(1, 10, 0, clients, playerViewing: true));
        Assert.Equal(Zhloe, progress.Poll(1, 10, 21000, clients));
        progress.Poll(1, 10, 21100, clients, new(Zhloe, 36, 150));
        Assert.Null(progress.Count(Zhloe));
        Assert.Equal(Zhloe, progress.Poll(1, 10, 21400, clients));
        progress.Poll(1, 10, 21500, clients, new(Zhloe, 37, 150));
        Assert.Equal(37, progress.Count(Zhloe));
    }

    [Fact]
    public void TwoAllowancesSpentBetweenSamplesNeedBothCredits()
    {
        var observations = new DeliveryTitleObservations();
        observations.Bind(1, 10);
        observations.ObserveUse(Zhloe, 1, 37, 150, 100, mayRequest: true);
        observations.ObserveUse(Zhloe, 3, 37, 150, 200, mayRequest: true);
        observations.Accept(Zhloe, 38);
        Assert.True(observations.RefreshDue(Zhloe, 300));
        Assert.Equal(39, observations.Minimum(Zhloe));
        observations.Accept(Zhloe, 39);
        Assert.False(observations.RefreshDue(Zhloe, 400));
    }

    [Fact]
    public void TheFirstNewWeekSampleMayStillBeLastWeeksAllowance()
    {
        var observations = new DeliveryTitleObservations();
        observations.Bind(1, 10);
        observations.ObserveUse(Zhloe, 6, 37, 150, 100, mayRequest: true);
        observations.Bind(1, 11);
        observations.ObserveUse(Zhloe, 6, 37, 150, 200, mayRequest: true);
        observations.ObserveUse(Zhloe, 0, 37, 150, 300, mayRequest: true);
        Assert.False(observations.RefreshDue(Zhloe, 300));
        observations.ObserveUse(Zhloe, 1, 37, 150, 400, mayRequest: true);
        Assert.True(observations.RefreshDue(Zhloe, 400));
    }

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
