using System;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public class CosmicSpecialGatherTests
{
    private static CosmicMission Master(uint text = 312)
    {
        var m = CosmicGatherTests.Gatherer(1619, GatherGoal.ToolMastery, timeLimit: 120);
        var o = m.Objective! with { Text = text, Goal = GatherGoals.FromText(text), BonusSeconds = 60 };
        return m with { Planet = Planet.Auxesia, Kinds = MissionKind.Master, ClassJob = text < 315 ? 16u : 18u, Silver = 0, Gold = 0,
            Objectives = [o with { Bronze = 2250 }, o with { Bronze = 7500, BonusSeconds = 120 }, o with { Bronze = 0, BonusSeconds = 0 }] };
    }

    [Theory]
    [InlineData(2249, 0, 120)] [InlineData(2250, 1, 180)] [InlineData(7500, 2, 300)] [InlineData(80000, 2, 300)]
    public void TheFirstTwoScoreThresholdsExtendTheClockAndTheFinalStageKeepsScoring(uint score, int stage, int limit)
    {
        var m = Master();
        Assert.True(m.IsGatherMission);
        Assert.Equal(stage, m.MasteryStage(score));
        Assert.Equal(limit, m.TimeLimitAt(score));
        var s = new StellarState { Goal = m.Goal, MasteryStage = stage, Rank = Tier.None, SecondsLeft = 10 };
        Assert.Equal(stage > 0 ? StellarVerdict.Report : StellarVerdict.Abandon, StellarGathering.Decide(s).Verdict);
        Assert.Equal(StellarVerdict.KeepGathering, StellarGathering.Decide(s with { SecondsLeft = 100, Rank = Tier.Gold }).Verdict);
    }

    [Theory]
    [InlineData(312, GatherGoal.Items)] [InlineData(313, GatherGoal.ChainsAndBoons)] [InlineData(314, GatherGoal.CollectablesAndItems)]
    [InlineData(315, GatherGoal.FishNumberAndSize)] [InlineData(316, GatherGoal.FishCollectables)] [InlineData(317, GatherGoal.FishLargest)]
    public void EachMasteryMissionUsesItsOwnGatheringOrFishingRules(uint text, GatherGoal work)
        => Assert.Equal(work, Master(text).WorkGoal);

    [Fact]
    public void MasteryCompetesForRewardsWithoutAReportedMedalOrGoldStreak()
    {
        var m = Master() with { Reward = new MissionReward(30, 0, 0) { Score = 50 } };
        var choices = CosmicPicker.Rank([m], x => CosmicPicker.JudgeGatherer(x, null, null), _ => null);
        Assert.False(choices.SilverOnly);
        Assert.Equal(30, Assert.Single(choices.Choices).Credits);
        Assert.Equal(30, CosmicPicker.CreditsWithStreak(m, Tier.Gold, null, 4, 600));
        Assert.Equal(50, CosmicPicker.Score(m, Tier.Gold, null));
    }

    [Fact]
    public void MasteryCollectableMoochUsesTheSuppliedHooksetAndChangesBaitWhenTheRefinedStackRunsOut()
    {
        var m = Master(316);
        m = m with { Baits = [new(52248, 999), new(52251, 3)],
            Objectives = m.Objectives!.Select(o => o with { Action = StellarAction.MasteryHookset, ScoredItems = [52222], AreaFish = [52221, 52222] }).ToList() };
        var baseFish = MissionCatch.AnyFishInfo(52251) with { ItemId = 52221 };
        var target = MissionCatch.AnyFishInfo(0) with { ItemId = 52222, Mooch = [52221] };
        var shroud = MissionCatch.AnyFishInfo(52248) with { ItemId = 52224 };
        FishInfo? Fish(uint id) => id == 52221 ? baseFish : id == 52222 ? target : id == 52224 ? shroud : null;
        var full = FisherMissions.Plan(m, Fish, _ => 3);
        Assert.Null(full.SkipReason);
        Assert.True(full.Catch.KeepCollectables);
        Assert.Equal(FishingIds.MasteryHookset, full.Catch.HooksetAction);
        var cast = new RodCast(new CastContext(52221, false));
        var rule = new HookRule(52225, CatchRole.Target, 0, Tug.Legendary, HookSet.Powerful, null, null, false, LureKind.None);
        var bite = new RodSnapshot { Tug = Tug.Legendary, SinceCast = 17, Ready = _ => true };
        Assert.Equal(0u, CatchDecider.MissionHook(full.Catch, rule, cast, bite with { SinceCast = 14 }));
        Assert.Equal(FishingIds.MasteryHookset, CatchDecider.MissionHook(full.Catch, rule, cast, bite));
        Assert.Equal(52251u, Assert.Single(full.Catch.Targets).Bait);
        var fallback = Assert.Single(FisherMissions.Plan(m, Fish, id => id == 52248 ? 990 : 0).Catch.Targets);
        Assert.Equal(52248u, fallback.Bait);
        Assert.Equal(new uint[] { 52224, 52221 }, fallback.Fish.Mooch);
        var tally = new FisherTally(m);
        Assert.False(tally.Add(52222, 1));
        Assert.True(tally.Add(52222, 1, collectable: true));
    }

    [Fact]
    public void TheDiversitySurveySpendsRefinedMayfliesOnTheTwoFishTheyCanCatch()
    {
        var m = Master(315);
        m = m with { Baits = [new(52247, 999), new(52250, 3)],
            Objectives = m.Objectives!.Select(o => o with { ScoredItems = [52214, 52218, 52219] }).ToList() };
        FishInfo Fish(uint id) => MissionCatch.AnyFishInfo(52247) with { ItemId = id };
        var plan = FisherMissions.Plan(m, Fish, _ => 3);
        Assert.Equal(new uint[] { 52218, 52219 }, plan.Catch.TargetIds);
        Assert.All(plan.Catch.Targets, fish => Assert.Equal(52250u, fish.Bait));
        Assert.All(FisherMissions.Plan(m, Fish, id => id == 52247 ? 30 : 0).Catch.Targets, fish => Assert.Equal(52247u, fish.Bait));
    }

    [Fact]
    public void ATimeAttackReportsItsFirstMedalWhileAScoredReductionKeepsWorking()
    {
        var s = new StellarState { Goal = GatherGoal.Reduction, TimedReduction = true, Rank = Tier.Bronze, SecondsLeft = 100 };
        Assert.Equal(StellarVerdict.Report, StellarGathering.Decide(s).Verdict);
        Assert.Equal(StellarVerdict.KeepGathering, StellarGathering.Decide(s with { TimedReduction = false }).Verdict);
    }

    [Fact]
    public void ReductionSelectsASingleReducibleCollectableOnAMissionNodeAndChecksBothPouchChanges()
    {
        var slots = new[] { new MissionSlot(0, 52057, 0, false), new MissionSlot(1, 52060, 0, true), new MissionSlot(2, 52059, 0, true) };
        Assert.Equal(1, StellarReduction.SourceSlot(slots, id => id == 52060));
        Assert.Equal(-1, StellarReduction.SourceSlot(slots, _ => true));
        var receipt = new StellarReduction.Receipt(52060, 3, 52062, 18);
        Assert.False(receipt.Confirmed(id => id == 52060 ? 3 : 20));
        Assert.False(receipt.Confirmed(id => id == 52060 ? 2 : 18));
        Assert.True(receipt.Confirmed(id => id == 52060 ? 2 : 20));
    }
}
