using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Deliveries.Logic;
using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class DiademFix2Tests
{
    [Theory]
    [InlineData(DiademGoal.Gather, true, false, RunWork.Fishing)]
    [InlineData(DiademGoal.Shopping, true, false, RunWork.Fishing)]
    [InlineData(DiademGoal.Gather, false, false, RunWork.None)]
    [InlineData(DiademGoal.Fortune, true, true, RunWork.None)]
    [InlineData(DiademGoal.Skyward, true, false, RunWork.None)]
    [InlineData(DiademGoal.Skyward, false, true, RunWork.Fishing)]
    public void OnlySkywardLimitsTheFishingGuardToActiveFishing(DiademGoal goal, bool fishTarget, bool fishingNow, RunWork expected)
        => Assert.Equal(expected, DiademWork.Of(goal, fishTarget, fishingNow, null));

    [Fact]
    public void SkywardUsesTheIngredientTripsFishingGuard()
    {
        Assert.Equal(RunWork.Fishing, DiademWork.Of(DiademGoal.Skyward, false, false, RunWork.Fishing));
        Assert.Equal(RunWork.None, DiademWork.Of(DiademGoal.Skyward, true, false, RunWork.None));
    }

    [Fact]
    public void UnconfirmedItemsCannotUseTheSkysteelRotationEvenWithPositionsOrLivePoints()
    {
        var unconfirmed = new HashSet<uint> { 11 };
        var route = new DiademNodes(unconfirmed);
        DiademNode[] nodes = [
            new(33843, 803, 16, 0, [new(11, 80)], [new(1, 0, 0)]),
            new(33644, 786, 16, 0, [new(10, 80)], [new(2, 0, 0)])];
        var target = new DiademTarget(11, "Jade", 16, 80, 0, 0);
        Assert.Contains("not confirmed", DiademNodes.Refusal(unconfirmed, target.ItemId));
        Assert.Null(route.Choose(nodes, target, 80, 0, default, new() { [33843] = default }));
        Assert.Null(DiademNodes.Refusal(unconfirmed, 10));
        Assert.Equal(33644u, route.Choose(nodes, target with { ItemId = 10 }, 80, 0, default, [])?.Node.Point);
    }

    [Fact]
    public void MissingScoreStartsWithABaselineAndComparisonsUseTheOriginalReading()
    {
        var scores = new Dictionary<uint, int> { [8] = 100 };
        var now = DateTime.UtcNow;
        var initial = SkywardCheck.AfterTrade(now, scores, 16);
        Assert.Null(initial.Before);
        Assert.Equal(ScoreResult.Confirmed, initial.Poll(now, 0));
        scores[16] = 0;
        var check = SkywardCheck.AfterTrade(now, scores, 16);
        scores.Clear();
        Assert.Equal(0, check.Before);
        Assert.Equal(ScoreResult.Retry, check.Poll(now, 0));
        Assert.Equal(ScoreResult.NoIncrease, check.Poll(now.AddSeconds(15), null));
    }

    [Fact]
    public void StockWaitIsBoundedPerClassAndClearsWhenStockReturns()
    {
        var wait = new SkywardStockWait();
        var now = DateTime.UtcNow;
        Assert.False(wait.Expired(8, now));
        Assert.False(wait.Expired(8, now.AddSeconds(119)));
        Assert.True(wait.Expired(8, now.AddMinutes(2)));
        Assert.False(wait.Expired(9, now.AddMinutes(2)));
        wait.Clear();
        Assert.False(wait.Expired(9, now.AddMinutes(5)));
        Assert.False(wait.Expired(16, now.AddMinutes(6)));
        wait.Clear();
        Assert.False(wait.Expired(16, now.AddMinutes(12)));
    }

    [Fact]
    public void AChildRefusalAllowsAnotherRecipeAndOnlySafetyFailuresEndTheExpedition()
    {
        static DiademOrder Failed(bool review, bool safety)
        {
            var order = new DiademOrder(new(42, 3), new Trip { Failure = "reason", NeedsReview = review, SafetyStop = safety });
            order.Tick();
            Assert.Equal("reason", order.Status);
            return order;
        }
        Assert.Equal(SkywardFailure.RefuseRecipe, SkywardPlan.SupplyFailure(Failed(false, false)));
        Assert.Equal(SkywardFailure.SkipClass, SkywardPlan.SupplyFailure(Failed(true, false)));
        Assert.Equal(SkywardFailure.Stop, SkywardPlan.SupplyFailure(Failed(true, true)));
        Assert.Equal(SkywardFailure.Stop, SkywardPlan.SupplyFailure(Failed(false, true)));
    }

    [Fact]
    public void AnOpenPromptAtTheCounterPreventsBothRetryingAndSkipping()
    {
        Assert.Equal(SkywardFailure.Stop, SkywardPlan.CounterFailure(windowOpen: true, recipeRefused: true, beforeTrade: true));
        Assert.Equal(SkywardFailure.Stop, SkywardPlan.CounterFailure(windowOpen: true, recipeRefused: false, beforeTrade: true));
        Assert.Equal(SkywardFailure.RefuseRecipe, SkywardPlan.CounterFailure(windowOpen: false, recipeRefused: true, beforeTrade: true));
        Assert.Equal(SkywardFailure.SkipClass, SkywardPlan.CounterFailure(windowOpen: false, recipeRefused: false, beforeTrade: true));
        Assert.Equal(SkywardFailure.Stop, SkywardPlan.CounterFailure(windowOpen: false, recipeRefused: false, beforeTrade: false));
    }

    [Fact]
    public void EmptyUmbralTargetsStayOutOfTheRankingUntilTheWeatherChanges()
    {
        var window = new SkywardWeather();
        SkywardOption[] choices = [new(10, 30, 1, 1, 133), new(11, 20, 1, 1, 133), new(12, 10, 1, 1)];
        uint? Pick() => SkywardPlan.Best(choices, window.Current, window.Depleted)?.Id;
        window.Observe(133);
        Assert.Equal(10u, Pick());
        window.Empty(new(10, "Ore", 16, 80, 133, 0));
        Assert.Equal(11u, Pick());
        window.Empty(new(11, "Stone", 16, 80, 133, 0));
        window.Observe(133);
        Assert.Equal(12u, Pick());
        Assert.Null(SkywardPlan.Best(choices[..2], window.Current, window.Depleted));
        window.Observe(0);
        window.Observe(133);
        Assert.Equal(12u, Pick());
        window.Observe(2);
        window.Observe(133);
        Assert.Equal(10u, Pick());
        window.Empty(new(10, "Ore", 16, 80, 133, 0));
        window.Clear();
        window.Observe(133);
        Assert.Equal(10u, Pick());
    }

    [Fact]
    public void SupplyContinuesInTheSameWindowOnlyForAnotherNeededFullBatch()
    {
        var now = DateTime.UtcNow;
        var progress = new ApprovedProgress(wanted: 7, freeAtStart: 2);
        var first = new InspectionReceipt(30, 2, 10, now);
        var second = new InspectionReceipt(20, 6, 10, now.AddSeconds(15));
        Assert.Null(progress.Record(first.Measured(20, 6, now.AddSeconds(12))!.Value, free: 6));
        Assert.True(progress.AnotherBatch(20, 20, 5));
        Assert.False(progress.AnotherBatch(4, 20, 5));
        Assert.False(progress.AnotherBatch(20, 4, 5));
        Assert.Null(progress.Record(second.Measured(10, 9, now.AddSeconds(27))!.Value, free: 9));
        Assert.False(progress.AnotherBatch(10, 10, 5));
        progress.Recheck(free: 8);
        Assert.Equal(6, progress.Received);
        progress.Recheck(free: 20);
        Assert.Equal(7, progress.Received);
    }

    [Fact]
    public void TwoStalledReceiptsEndEvenAMultiStackInspection()
    {
        var progress = new ApprovedProgress(20, 0);
        Assert.Null(progress.Record(0, free: 0));
        Assert.True(progress.AnotherBatch(15, 15, 5));
        Assert.NotNull(progress.Record(0, free: 0));
        Assert.False(progress.AnotherBatch(10, 10, 5));
        Assert.NotNull(progress.Refusal);
    }

    [Fact]
    public void MovedCategoryAndKeyNumbersDoNotConfuseFishingSeriesWithSkywardScores()
    {
        SkywardAchievement[] rows = [
            new(11, 9001, 200, 0, 20), new(12, 9001, 200, 0, 50), new(13, 9001, 200, 9, 100),
            new(21, 770, 57, 0, 20), new(22, 770, 57, 0, 50), new(23, 770, 57, 19, 100),
            new(31, 9001, 57, 0, 7), new(32, 9001, 57, 0, 23), new(33, 9001, 57, 19, 40),
            new(41, 813, 81, 0, 50), new(42, 813, 81, 10, 100)];
        var tiers = SkywardTiers.Find(rows);
        Assert.Equal(2, tiers.Count);
        Assert.Equal(new SkywardTiers(13, 20, 50, 100), tiers[8]);
        Assert.Equal(new SkywardTiers(23, 20, 50, 100), tiers[18]);
        Assert.False(tiers.ContainsKey(9));
    }

    [Fact]
    public void WaitingBehindAScoreReadLeavesBothTitleAttemptsAvailable()
    {
        var slot = new AchievementProgressSlot();
        var progress = new DeliveryTitleProgress();
        var score = new object();
        slot.Sent(score, 0);
        uint? Poll(long now) => progress.Poll(1, 2, now, [new(70, 150, 0, false)],
            requestInFlight: now < 4000, tryRequest: _ => slot.Sent(progress, now, inFlight: now < 4000));
        for (var now = 0; now < 4000; now += 100)
        {
            Assert.Null(Poll(now));
            Assert.Null(progress.PendingId);
            Assert.True(progress.Reading);
        }
        slot.Release(score);
        Assert.False(slot.Sent(score, 4000));
        Assert.Equal(70u, Poll(4000));
        slot.Release(score);
        slot.Release(progress);
        Assert.Equal(70u, Poll(7000));
        slot.Release(progress);
        Assert.Null(Poll(10000));
        Assert.False(progress.Reading);
    }

    [Fact]
    public void AnAbandonedReaderOrWaiterExpiresButANativeRequestCannotBeOverwritten()
    {
        var slot = new AchievementProgressSlot();
        object abandoned = new(), gone = new(), current = new();
        Assert.True(slot.Sent(abandoned, 0));
        Assert.False(slot.Sent(gone, 10));
        Assert.False(slot.Sent(current, 100));
        Assert.False(slot.Sent(current, 5011, inFlight: true));
        Assert.True(slot.Sent(current, 5012));
        Assert.False(slot.Sent(abandoned, 5013));
        slot.Release(current);
        Assert.True(slot.Sent(abandoned, 5014));
    }

    [Fact]
    public void TheReaderThatJustFinishedCannotOvertakeEarlierWaiters()
    {
        var slot = new AchievementProgressSlot();
        object titles = new(), scores = new(), other = new();
        slot.Sent(titles, 0);
        Assert.False(slot.Available(scores, 100));
        Assert.False(slot.Available(other, 200));
        Assert.False(slot.Available(scores, 300));
        slot.Release(titles);
        Assert.False(slot.Available(titles, 400));
        Assert.False(slot.Available(other, 500));
        Assert.True(slot.Available(scores, 600));
        slot.Sent(scores, 600);
        Assert.False(slot.Available(scores, 601));
        slot.Release(scores);
        Assert.True(slot.Available(other, 700));
        slot.Release(other);
        Assert.True(slot.Available(titles, 800));
    }

    [Fact]
    public void AForcedStopPreservesATripThatAlreadyFinishedBetweenPolls()
    {
        var trip = new Trip();
        var order = new DiademOrder(new(42, 3), trip);
        trip.Tick();
        order.Stop(now: true);
        Assert.Equal(DiademResult.Done, order.Result);
        Assert.Equal("complete", order.Status);

        var active = new DiademOrder(new(42, 3), new Trip());
        active.Stop(now: true);
        Assert.Equal(DiademResult.Interrupted, active.Result);
    }

    private sealed class Trip : IDiademTrip
    {
        public bool Active { get; private set; } = true;
        public string Status => Active ? "working" : "complete";
        public string? Failure { get; init; }
        public bool NeedsReview { get; init; }
        public bool SafetyStop { get; init; }
        public int Received => 3;
        public void Tick() => Active = false;
        public void Stop(bool now) => Active = false;
    }
}
