using System;
using System.Numerics;
using Provenance.Modules.Deliveries.Logic;
using Xunit;

namespace Provenance.Tests;

public class DeliveryTitleVisitTests
{
    private static PlannedDelivery Visit(int lifetime, int used, int count)
    {
        var client = new DeliveryClient(1, "Zhloe", 1, 1, "", Vector3.Zero, 1, "", 60, 6, false, [], [], (0, 0))
        {
            TitleGoal = new(1784, "The Customer Is Always Right: Zhloe Aliapoh VI", "Zhloe's Best Friend", 150),
        };
        var request = new DeliveryRequest(new(0, 20, DeliveryKind.Craft, 1, false, 50, 60, 70, 1), null, false);
        var week = new ClientWeek(client, 4, 0, used, [request, null, null]) { TitleDeliveries = lifetime };
        return new(week, request, count, 0, 8, 0, 2, 0);
    }

    [Fact]
    public void TheLastDeliveryCanBeHandedOverOnceEvenIfTheAchievementReplyLags()
    {
        var planned = Visit(lifetime: 149, used: 2, count: 1);
        Assert.Null(DeliveryTitleVisit.Blocker(planned, true, 149, rank: 4, used: 2, remaining: 8));
        Assert.NotNull(DeliveryTitleVisit.Blocker(planned, true, 149, rank: 4, used: 3, remaining: 7));
    }

    [Theory]
    [InlineData(true, 150, 4, 2, 8)]
    [InlineData(true, null, 4, 2, 8)]
    [InlineData(false, 148, 4, 2, 8)]
    [InlineData(true, 148, 5, 2, 8)]
    [InlineData(true, 148, 4, 2, 0)]
    [InlineData(true, 148, 4, 6, 2)]
    [InlineData(true, 148, 4, 1, 8)]
    public void AStalePlanCannotSpendAnotherAllowance(bool selected, int? lifetime, int rank, int used, int remaining)
    {
        Assert.NotNull(DeliveryTitleVisit.Blocker(Visit(148, 2, 2), selected, lifetime, rank, used, remaining));
    }

    [Fact]
    public void AManualDeliveryUsesOneOfTheHandInsPlannedBeforeARankChange()
    {
        var planned = Visit(lifetime: 90, used: 2, count: 2);
        Assert.Null(DeliveryTitleVisit.Blocker(planned, true, 91, rank: 4, used: 3, remaining: 5));
        Assert.NotNull(DeliveryTitleVisit.Blocker(planned, true, 92, rank: 4, used: 4, remaining: 4));
    }

    [Fact]
    public void AFailedVisitLetsTheRunTryAnotherClientWithoutAnUnboundedReplan()
    {
        var rounds = new DeliveryTitleRounds();
        rounds.Failed(1);
        Assert.Contains(1u, rounds.Unavailable);
        Assert.True(rounds.CanReplan(round: 1, delivered: 0, remaining: 5, weeklyLimit: 12));
        rounds.BeginRound();
        rounds.Failed(1);
        Assert.False(rounds.CanReplan(2, 0, 5, 12));
    }

    [Fact]
    public void AChangedTitleGetsOneNewPlanBeforeMovingOn()
    {
        var rounds = new DeliveryTitleRounds();
        rounds.Failed(12, refresh: true);
        Assert.DoesNotContain(12u, rounds.Unavailable);
        Assert.True(rounds.CanReplan(1, 0, 4, 12));
        rounds.BeginRound();
        rounds.Failed(12, refresh: true);
        Assert.Contains(12u, rounds.Unavailable);
        Assert.True(rounds.CanReplan(2, 0, 4, 12));
        Assert.False(rounds.CanReplan(2, 1, 0, 12));
    }

    [Fact]
    public void TimeSpentAnsweringAStoryPromptDoesNotUseTheRewardOrHandInTimeout()
    {
        var clock = new DeliveryCutsceneClock();
        var handIn = DateTime.UnixEpoch;
        var choice = handIn.AddSeconds(15);
        clock.Pause(choice);
        clock.Pause(choice.AddSeconds(2));
        Assert.Equal(choice, clock.Now(choice.AddMinutes(8)));
        clock.Resume(choice.AddMinutes(8));
        Assert.Equal(handIn.AddSeconds(16), clock.Now(choice.AddMinutes(8).AddSeconds(1)));
        clock.Pause(choice.AddMinutes(8).AddSeconds(2));
        clock.Resume(choice.AddMinutes(10).AddSeconds(2));
        Assert.Equal(handIn.AddSeconds(18), clock.Now(choice.AddMinutes(10).AddSeconds(3)));
    }
}
