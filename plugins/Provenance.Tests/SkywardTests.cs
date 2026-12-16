using System.Collections.Generic;
using Provenance.Core.Logic.Character;
using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class SkywardTests
{
    [Fact]
    public void TheRotationDeterminesTheRewardAndBothCountersNeedScripRoom()
    {
        var supply = new RestorationSupply(1, 2, "crate", 8, 80, 255, 500, 850, 1000, 31, 47, 63)
            { BasePoints = 3, MidPoints = 10, HighPoints = 25 };
        Assert.Equal(0, supply.Points(499));
        Assert.Equal(3, supply.Points(500));
        Assert.Equal(10, supply.Points(999));
        Assert.Equal(25, supply.Points(1000));
        Assert.True(supply.Fits(9931, 1000, inspections: 6));
        Assert.False(supply.Fits(9937, 1000, inspections: 6));
    }

    [Fact]
    public void ACompletedSupportingGathererCanSupplyACrafterWithoutClaimingMorePoints()
    {
        Assert.Null(SkywardPlan.TurnInProblem(90, 90, ingredientCeiling: 90));
        Assert.NotNull(SkywardPlan.TurnInProblem(89, 89, ingredientCeiling: 90));
        Assert.NotNull(SkywardPlan.TurnInProblem(90, 89, ingredientCeiling: 90));
        Assert.NotNull(SkywardPlan.TurnInProblem(90, 90));
    }

    [Fact]
    public void TheRouteAccountsForNodesWorkedJustToAdvanceAndExcludesSkysteel()
    {
        DiademNode[] nodes = [
            new(33644, 786, 16, 0, [new(10, 80)], []),
            new(33645, 787, 16, 0, [new(20, 80)], []),
            new(33843, 803, 16, 0, [new(11, 80)], []),
            new(33836, 798, 16, 133, [new(30, 80)], [])];
        DiademTarget ore = new(10, "Ore", 16, 80, 0, 0);
        Assert.Equal(10, SkywardPlan.SecondsPerLandItem(ore, nodes, 12));
        Assert.Equal(5, SkywardPlan.SecondsPerLandItem(ore with { ItemId = 30, Weather = 133 }, nodes, 12));
        Assert.Equal(0, SkywardPlan.SecondsPerLandItem(ore with { ItemId = 55 }, nodes, 12));
    }

    [Fact]
    public void FishingTripsLimitWholeSetsAndCloudedTripsTakeOneSet()
    {
        SkywardOption fish = new(12, 10, 2, 150);
        Assert.Equal(4, fish.TripSets(1000, 1, 200, fishing: true));
        Assert.Equal(1, (fish with { Weather = 134 }).TripSets(1000, 1, 200, fishing: true));
        Assert.Equal(0, fish.TripSets(1000, 1, 0, fishing: true));
    }

    [Fact]
    public void OnlyTheFreshlyEarnedCardIsPlayedWhenChasingScore()
    {
        Assert.True(KupoFortune.FinishDrawing(remaining: 4, forScore: true));
        Assert.False(KupoFortune.FinishDrawing(remaining: 4, forScore: false));
        Assert.True(KupoFortune.FinishDrawing(remaining: 0, forScore: false));
    }

    [Fact]
    public void TheOtherAchievementReaderCannotOverwriteAnUnreadResponse()
    {
        var slot = new AchievementProgressSlot();
        object deliveries = new(), score = new();
        slot.Sent(deliveries, 1000);
        Assert.False(slot.Available(score, 1200));
        slot.Release(score);
        Assert.False(slot.Available(score, 1200));
        slot.Release(deliveries);
        Assert.True(slot.Available(score, 1200));
        slot.Sent(score, 1400);
        Assert.False(slot.Available(deliveries, 1500));
        Assert.True(slot.Available(deliveries, 6500)); // a stopped reader cannot hold it forever
    }

    [Fact]
    public void AChangedScoreBeforeTheExchangeStopsInsteadOfCreditingItToTheTrade()
    {
        Assert.Null(SkywardPlan.BeforeTradeProblem(40, 40));
        Assert.Contains("45", SkywardPlan.BeforeTradeProblem(40, 45));
        Assert.Contains("39", SkywardPlan.BeforeTradeProblem(40, 39));
    }

    [Fact]
    public void ScoreWorkChecksTheBaselineThenUsesTheRightCounter()
    {
        Assert.Equal(SkywardWork.Read, SkywardPlan.Work(8, null, 30));
        Assert.Equal(SkywardWork.Deliver, SkywardPlan.Work(8, 29, 30));
        Assert.Equal(SkywardWork.Inspect, SkywardPlan.Work(16, 29, 30));
        Assert.Equal(SkywardWork.Inspect, SkywardPlan.Work(18, 0, 30));
        Assert.Equal(SkywardWork.Done, SkywardPlan.Work(18, 30, 30));
    }

    [Fact]
    public void OnlyNewCompleteSetsCanBeInspectedAndNeverMoreThanThereIsRoomFor()
    {
        Assert.Equal(0, SkywardPlan.ToInspect(104, 100, 50, 5, 6, 12));
        Assert.Equal(10, SkywardPlan.ToInspect(118, 100, 50, 5, 6, 12));
        Assert.Equal(5, SkywardPlan.ToInspect(118, 100, 5, 5, 6, 12));
        Assert.Equal(0, SkywardPlan.ToInspect(118, 100, 5, 5, 6, 5));
    }

    [Fact]
    public void TheSkysteelPointsAreSeparateFromTheOrdinaryRotation()
    {
        var route = new DiademNodes(new HashSet<uint>());
        DiademNode[] nodes = [
            new(33644, 786, 16, 0, [new(10, 80)], [new(1, 0, 0)]),
            new(33843, 803, 16, 0, [new(11, 80)], [new(100, 0, 0)]),
            new(33844, 803, 16, 0, [new(11, 80)], [new(150, 0, 0)]),
            new(33845, 803, 16, 0, [new(11, 80)], [new(200, 0, 0)])];
        DiademTarget jade = new(11, "Jade", 16, 80, 0, 0);
        Assert.Equal(33843u, route.Choose(nodes, jade, 80, 0, default, new() { [33644] = default })?.Node.Point);
        route.Harvested(33843);
        Assert.Equal(33844u, route.Choose(nodes, jade, 80, 0, default, [])?.Node.Point);
        route.Harvested(33844);
        Assert.Equal(33845u, route.Choose(nodes, jade, 80, 0, default, [])?.Node.Point);
        route.Harvested(33845);
        Assert.Equal(33843u, route.Choose(nodes, jade, 80, 0, default, [])?.Node.Point);
        Assert.Equal(33644u, route.Choose(nodes, jade with { ItemId = 10 }, 80, 0, default, new() { [33844] = default })?.Node.Point);
    }

    [Fact]
    public void TheSheetSuppliesTheThresholdsAndTheCeiling()
    {
        var tiers = new SkywardTiers(47, 10, 40, 90);
        Assert.Equal(0, tiers.Tier(9));
        Assert.Equal(1, tiers.Tier(39));
        Assert.Equal(2, tiers.Tier(40));
        Assert.Equal(3, tiers.Tier(90));
        Assert.Equal(90, tiers.Clamp(120));
    }

    [Fact]
    public void OnlyAFreshReplyForThisCharacterAndTierCanConfirmATurnIn()
    {
        var previous = new SkywardReply(47, 19, 90);
        var read = new SkywardRead(123, new(47, 10, 40, 90), previous);
        Assert.Null(read.Accept(123, previous));
        Assert.Null(read.Accept(123, new(46, 20, 90)));
        Assert.Null(read.Accept(123, new(47, 20, 89)));
        Assert.Null(read.Accept(456, new(47, 20, 90)));
        Assert.Equal(20, read.Accept(123, new(47, 20, 90)));
        read.RequestStarted();
        Assert.Equal(19, read.Accept(123, previous));
        Assert.Contains("19", SkywardPlan.TurnInProblem(19, 19));
        Assert.Contains("18", SkywardPlan.TurnInProblem(19, 18));
        Assert.Null(SkywardPlan.TurnInProblem(19, 20));
    }

    [Fact]
    public void FullBatchesAreRankedByPointsPerHourInTheCurrentWeather()
    {
        SkywardOption[] materials = [new(10, 13, 5, 4), new(11, 14, 5, 6), new(12, 15, 5, 4, Weather: 133), new(13, 0, 1, 1)];
        Assert.Equal(10u, SkywardPlan.Best(materials, 0)?.Id);
        Assert.Equal(12u, SkywardPlan.Best(materials, 133)?.Id);
        Assert.Equal(2, SkywardPlan.Sets(14, 13, 5, 3, 10));
        Assert.Equal(1, SkywardPlan.Sets(40, 13, 5, 3, 4));
        Assert.Equal(0, SkywardPlan.Sets(40, 13, 5, 3, 2));
        Assert.Equal(0, SkywardPlan.Sets(0, 13, 5, 3, 100));
    }

    [Fact]
    public void AQuickerDeliveryCanBeatAHigherReward()
    {
        SkywardOption[] recipes = [new(101, 200, 1, 160), new(102, 150, 1, 80), new(103, 250, 1, 0)];
        Assert.Equal(102u, SkywardPlan.Best(recipes, 0)?.Id);
        Assert.Null(SkywardPlan.Best([], 0));
    }

    [Fact]
    public void TickedClassesRunInPageOrderUntilEachReachesTheTarget()
    {
        var order = SkywardPlan.Classes([18, 8, 9, 8, 17, 7, 19], job => job == 9 ? 79 : 80);
        Assert.Equal(new uint[] { 8, 17, 18 }, order);
        Assert.NotEmpty(SkywardPlan.LockedReason(79)!);
        Assert.Null(SkywardPlan.LockedReason(80));

        var scores = new Dictionary<uint, int> { [17] = 125, [18] = 10 };
        Assert.Equal(8u, SkywardPlan.Next(order, scores, 100)); // unread cannot be skipped
        scores[8] = 99;
        Assert.Equal(8u, SkywardPlan.Next(order, scores, 100));
        scores[8] = 100;
        Assert.Equal(18u, SkywardPlan.Next(order, scores, 100));
        scores[18] = 100;
        Assert.Null(SkywardPlan.Next(order, scores, 100));
    }
}
