using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Catalog;
using Provenance.Modules.Deliveries.Logic;
using Xunit;

namespace Provenance.Tests;

public class DeliveryPlannerTests
{
    private static DeliveryReward Pay(int scrips, int gil, int multiplier = 100, int satisfaction = 80, byte currency = 2)
        => new(1, currency, new[] { scrips - 40, scrips - 20, scrips }, 6, new[] { 0, 0, 0 }, new[] { satisfaction, satisfaction, satisfaction },
            new[] { gil - 300, gil - 150, gil }, multiplier);

    private static DeliveryClient Client(uint id) => new(id, $"Client {id}", id, 1, "Somewhere", Vector3.Zero, 1, "Unlock", 60, 6, false,
        Enumerable.Range(1, 5).Select(l => new DeliveryLevel(l, l, l < 5 ? 480 : 0, Array.Empty<(uint, int, bool)>())).ToList(),
        Array.Empty<DeliveryQuest>(), (0, 0));

    private static DeliveryRequest Req(DeliveryKind kind, DeliveryReward pay, bool bonus = false)
        => new(new DeliveryCandidate(0, (uint)(100 + (int)kind), kind, 1, bonus, 50, 60, 70, 1), pay, bonus);

    private static ClientWeek Week(uint id, int rank, int satisfaction = 0, int used = 0, DeliveryReward? pay = null, bool bonus = false)
    {
        pay ??= Pay(150, 1000, bonus ? 150 : 100, rank < 5 ? 80 : 0);
        return new ClientWeek(Client(id), rank, satisfaction, used,
            new DeliveryRequest?[] { Req(DeliveryKind.Craft, pay, bonus), Req(DeliveryKind.Gather, pay, bonus), Req(DeliveryKind.Fish, pay, bonus) });
    }

    private static DeliveryOptions Options(DeliveryGoal goal, bool anyway = false, params uint[] clients)
        => new(goal, new HashSet<uint>(clients.Length > 0 ? clients : Enumerable.Range(1, 12).Select(i => (uint)i)),
            new HashSet<DeliveryKind> { DeliveryKind.Craft, DeliveryKind.Gather }, true, anyway);

    private static readonly DeliveryAbility Can = new(true, 2, 8);
    private static readonly Dictionary<byte, int> NoScrips = new();

    private static ClientWeek TitleWeek(uint id, int? deliveries, int rank = 5, int satisfaction = 0, int used = 0, bool bonus = false)
    {
        var week = Week(id, rank, satisfaction, used, bonus: bonus);
        return week with
        {
            Client = week.Client with { TitleGoal = new DeliveryTitle(1000 + id, $"Client {id} VI", $"Title {id}", 150) },
            TitleDeliveries = deliveries,
        };
    }

    [Fact]
    public void TitlesAtRankFiveUseTheLowestTierAndFinishTheClosestClientFirst()
    {
        var weeks = new[] { TitleWeek(3, 147, bonus: true), TitleWeek(2, 149), TitleWeek(1, 147) };
        var plan = DeliveryPlanner.Plan(weeks, _ => null, (_, _) => Can, 5, Options(DeliveryGoal.Achievements), NoScrips);

        Assert.Equal(new uint[] { 2, 1, 3 }, plan.Deliveries.Select(d => d.Client.Id));
        Assert.Equal(new[] { 1, 3, 1 }, plan.Deliveries.Select(d => d.Count));
        Assert.All(plan.Deliveries, d => Assert.Equal(50, d.Collectability));
    }

    [Fact]
    public void TitlesOnlySpendAllowancesOnSelectedUnlockedClientsWithKnownUnfinishedTitles()
    {
        var noTitle = Week(4, 5);
        var weeks = new[] { TitleWeek(1, 150), TitleWeek(2, null), TitleWeek(3, 149), noTitle, TitleWeek(5, 147), TitleWeek(6, 140) };
        var plan = DeliveryPlanner.Plan(weeks, w => w.Client.Id == 3 ? "locked" : null, (_, _) => Can,
            12, Options(DeliveryGoal.Achievements, false, 1, 2, 3, 4, 6), NoScrips);

        Assert.Equal(6u, Assert.Single(plan.Deliveries).Client.Id);
        Assert.Equal(6, plan.Count);
        Assert.Contains(plan.Skipped, s => s.Client.Id == 1 && s.Why.Contains("earned"));
        Assert.Contains(plan.Skipped, s => s.Client.Id == 2 && s.Why.Contains("progress"));
        Assert.Contains(plan.Skipped, s => s.Client.Id == 3 && s.Why == "locked");
        Assert.Contains(plan.Skipped, s => s.Client.Id == 4 && s.Why.Contains("title"));
    }

    [Fact]
    public void TitleHandInsReplanAtRankChangesAndKeepLifetimeProgressAcrossTheWeeklyReset()
    {
        var oldWeek = TitleWeek(1, 142, rank: 4, satisfaction: 400, used: 4);
        var plan = DeliveryPlanner.Plan(new[] { oldWeek }, _ => null, (_, _) => Can, 2, Options(DeliveryGoal.Achievements), NoScrips);
        Assert.Equal(1, plan.Count);
        var nextWeek = TitleWeek(1, 143);
        var afterReset = DeliveryPlanner.Plan(new[] { nextWeek }, _ => null, (_, _) => Can, 12, Options(DeliveryGoal.Achievements), NoScrips);
        Assert.Equal(6, afterReset.Count);
        var finalWeek = TitleWeek(1, 149);
        var finish = DeliveryPlanner.Plan(new[] { finalWeek }, _ => null, (_, _) => Can, 12, Options(DeliveryGoal.Achievements), NoScrips);
        Assert.Equal(1, finish.Count);
    }

    [Fact]
    public void TheClosestClientKeepsFirstClaimOnAllowancesAfterTheirRequestsChange()
    {
        var close = TitleWeek(1, 23, rank: 4, satisfaction: 400);
        var farther = TitleWeek(2, 0, rank: 1);
        var next = DeliveryPlanner.Plan(new[] { close, farther }, _ => null, (_, _) => Can,
            3, Options(DeliveryGoal.Achievements), NoScrips);
        Assert.Equal(1u, Assert.Single(next.Deliveries).Client.Id);
        Assert.Equal(1, next.Count);

        var rankedUp = TitleWeek(1, 24, used: 1);
        var rest = DeliveryPlanner.Plan(new[] { rankedUp, farther }, _ => null, (_, _) => Can,
            2, Options(DeliveryGoal.Achievements), NoScrips);
        Assert.Equal(1u, Assert.Single(rest.Deliveries).Client.Id);
        Assert.Equal(2, rest.Count);
    }

    [Fact]
    public void AFailedVisitLetsTheRunTryTheNextTitleAndLeavesTheWeeklyPreviewIntact()
    {
        var clients = new[] { TitleWeek(1, 23, rank: 4, satisfaction: 400), TitleWeek(2, 0, rank: 1) };
        var options = Options(DeliveryGoal.Achievements);
        var first = DeliveryPlanner.Plan(clients, _ => null, (_, _) => Can, 3, options, NoScrips);
        Assert.Equal(1u, Assert.Single(first.Deliveries).Client.Id);

        var retry = DeliveryPlanner.Plan(clients, _ => null, (_, _) => Can, 3, options, NoScrips, new HashSet<uint> { 1 });
        Assert.Equal(2u, Assert.Single(retry.Deliveries).Client.Id);
        Assert.Equal(3, retry.Count);
        Assert.Contains(retry.Skipped, s => s.Client.Id == 1 && s.Why.Contains("visit"));

        var preview = DeliveryPlanner.Plan(clients, _ => null, (_, _) => Can, 3, options, NoScrips);
        Assert.Equal(1u, Assert.Single(preview.Deliveries).Client.Id);
    }

    [Fact]
    public void TheTitleGoalShowsWhyItStoppedWithoutSwitchingToAnotherReward()
    {
        DeliveryPlan Plan(ClientWeek week, int remaining) =>
            DeliveryPlanner.Plan(new[] { week }, _ => null, (_, _) => Can, remaining, Options(DeliveryGoal.Achievements), NoScrips);

        var earned = Plan(TitleWeek(1, 150), 12);
        Assert.Empty(earned.Deliveries);
        Assert.Equal("All selected delivery titles are earned.", earned.EmptyReason);
        var missing = Plan(TitleWeek(1, null), 12);
        Assert.Empty(missing.Deliveries);
        Assert.Contains("progress", missing.EmptyReason);
        var exhausted = Plan(TitleWeek(1, 100), 0);
        Assert.Equal("No custom deliveries left this week.", exhausted.EmptyReason);
    }

    [Fact]
    public void TitlePlansUseAvailableScripRoomAndAnotherItemWhenItsRewardsFit()
    {
        var craft = Pay(150, 1000, currency: 2);
        var gather = Pay(150, 1000, currency: 4) with { SecondCurrency = 7, Second = new[] { 70, 80, 90 } };
        var requests = new DeliveryRequest?[] { Req(DeliveryKind.Craft, craft, bonus: true), Req(DeliveryKind.Gather, gather), null };
        var weeks = new[] { TitleWeek(3, 145, rank: 3) with { Requests = requests }, TitleWeek(2, 148, rank: 2) with { Requests = requests } };
        var held = new Dictionary<byte, int> { [2] = 4000, [4] = 3600, [7] = 3780 };
        var options = Options(DeliveryGoal.Achievements, anyway: true);
        var plan = DeliveryPlanner.Plan(weeks, _ => null, (_, _) => Can with { EarnsSecondCurrency = true }, 12, options, held);

        // Two deliveries (220 purple and 140 orange) to client 2, then room for one more.
        Assert.Equal(new uint[] { 2, 3 }, plan.Deliveries.Select(d => d.Client.Id));
        Assert.Equal(new[] { 2, 1 }, plan.Deliveries.Select(d => d.Count));
        Assert.All(plan.Deliveries, d => Assert.Equal(DeliveryKind.Gather, d.Kind));
        // A crafter/gatherer below the level cap earns only the first currency.
        var belowCap = DeliveryPlanner.Plan(weeks, _ => null, (_, _) => Can, 12, options, new Dictionary<byte, int> { [2] = 4000, [7] = 4000 });
        Assert.Equal(7, belowCap.Count);
    }

    [Fact]
    public void TitlesUseQualifyingItemsAlreadyInTheBagsEvenWhenMoreCannotBeMade()
    {
        var client = TitleWeek(1, 147);
        var gatherInBags = Can with { BagsOnly = true, BagCollectabilities = new[] { 70, 49, 50, 60 } };
        var plan = DeliveryPlanner.Plan(new[] { client }, _ => null,
            (_, r) => r.Item.Kind == DeliveryKind.Gather ? gatherInBags : Can, 12, Options(DeliveryGoal.Achievements), NoScrips);
        var stock = Assert.Single(plan.Deliveries);
        Assert.Equal(DeliveryKind.Gather, stock.Kind);
        Assert.Equal(3, stock.Count);

        var limited = DeliveryPlanner.Plan(new[] { client }, _ => null,
            (_, r) => r.Item.Kind == DeliveryKind.Gather ? gatherInBags : DeliveryAbility.No("no crystals"),
            12, Options(DeliveryGoal.Achievements), new Dictionary<byte, int> { [2] = 3750 });
        // The lowest two in the bags pay 110 and 130. The below-minimum item is rejected and the 150 would overflow.
        Assert.Equal(2, limited.Count);
    }

    [Fact]
    public void TheClosestTitleCanSwitchRequestsBetweenRoundsWhenItsScripsFillUp()
    {
        var requests = new DeliveryRequest?[] { Req(DeliveryKind.Craft, Pay(150, 1000)), Req(DeliveryKind.Gather, Pay(150, 1000, currency: 4)), null };
        var near = TitleWeek(1, 148) with { Requests = requests };
        var far = TitleWeek(2, 20) with { Requests = requests };
        var initial = new Dictionary<byte, int> { [2] = 3890, [4] = 3890 };
        var first = DeliveryPlanner.Plan(new[] { near, far }, _ => null, (_, _) => Can, 2, Options(DeliveryGoal.Achievements), initial);
        Assert.Equal(DeliveryKind.Craft, Assert.Single(first.Deliveries).Kind);
        Assert.Equal(1, first.Count);

        var updated = near with { TitleDeliveries = 149, Used = 1 };
        var second = DeliveryPlanner.Plan(new[] { updated, far }, _ => null, (_, _) => Can, 1, Options(DeliveryGoal.Achievements),
            new Dictionary<byte, int> { [2] = 4000, [4] = 3890 });
        var finish = Assert.Single(second.Deliveries);
        Assert.Equal((1u, DeliveryKind.Gather, 1), (finish.Client.Id, finish.Kind, finish.Count));
    }

    [Fact]
    public void RankingUpGoesToTheLowestClientsFirstAndStopsAtTheLevelUp()
    {
        var weeks = new[] { Week(1, 5), Week(2, 3, 400), Week(3, 2, 0) };
        var plan = DeliveryPlanner.Plan(weeks, _ => null, (_, _) => Can, 12, Options(DeliveryGoal.RankUp), NoScrips);
        Assert.Equal(new uint[] { 3, 2, 1 }, plan.Deliveries.Select(d => d.Client.Id));
        // Level 2 at 0 of 480, 80 a delivery: 6. Level 3 at 400 of 480: 1. The top-level client gets the 5 left.
        Assert.Equal(new[] { 6, 1, 5 }, plan.Deliveries.Select(d => d.Count));
        Assert.All(plan.Deliveries.Where(d => !d.Week.Maxed), d => Assert.Equal(0, d.Tier));
    }

    [Fact]
    public void TheWeeksTwelveAreNeverExceeded()
    {
        var weeks = Enumerable.Range(1, 5).Select(i => Week((uint)i, 5)).ToArray();
        var plan = DeliveryPlanner.Plan(weeks, _ => null, (_, _) => Can, 12, Options(DeliveryGoal.Scrips), NoScrips);
        Assert.Equal(12, plan.Count);
        Assert.All(plan.Deliveries, d => Assert.True(d.Count <= 6));
    }

    [Fact]
    public void BonusRequestsComeFirst()
    {
        var weeks = new[] { Week(1, 5, pay: Pay(300, 5000)), Week(2, 5, bonus: true) };
        var plan = DeliveryPlanner.Plan(weeks, _ => null, (_, _) => Can, 6, Options(DeliveryGoal.Scrips), NoScrips);
        Assert.Single(plan.Deliveries);
        Assert.Equal(2u, plan.Deliveries[0].Client.Id);
        Assert.Equal(225, plan.Deliveries[0].ScripsEach); // 150 x 1.5
    }

    [Fact]
    public void RankingUpServesClientsBelowTheTopBeforeBonusRequests()
    {
        // Two top-level clients with bonus requests, two below the top: ranking up goes to the lower ones first.
        var weeks = new[] { Week(2, 5, bonus: true), Week(4, 5, bonus: true), Week(5, 2, 0), Week(6, 1, 0, pay: Pay(150, 1000, satisfaction: 30)) };
        var plan = DeliveryPlanner.Plan(weeks, _ => null, (_, _) => Can, 12, Options(DeliveryGoal.RankUp), NoScrips);
        Assert.Equal(new uint[] { 6, 5 }, plan.Deliveries.Select(d => d.Client.Id));
        // Level 1 needs 480 here at 30 a delivery: the week's 6. Level 2 at 80: 6 more. Nothing left for the bonus ones.
        Assert.Equal(12, plan.Count);
        Assert.Equal(6, plan.Deliveries[0].Count);
        // With fewer below the top, the bonus requests take what's left, the first of them before plain ones.
        var some = DeliveryPlanner.Plan(new[] { Week(1, 5), Week(2, 5, bonus: true), Week(6, 4, 400) }, _ => null, (_, _) => Can, 12, Options(DeliveryGoal.RankUp), NoScrips);
        Assert.Equal(new uint[] { 6, 2, 1 }, some.Deliveries.Select(d => d.Client.Id));
        Assert.Equal(new[] { 1, 6, 5 }, some.Deliveries.Select(d => d.Count));
    }

    [Fact]
    public void FishWaitsWhenCraftingOrGatheringWorks()
    {
        var options = Options(DeliveryGoal.Scrips) with { Kinds = new HashSet<DeliveryKind> { DeliveryKind.Craft, DeliveryKind.Gather, DeliveryKind.Fish } };
        var plan = DeliveryPlanner.Plan(new[] { Week(1, 5) }, _ => null,
            (_, r) => r.Item.Kind == DeliveryKind.Craft ? DeliveryAbility.No("no crafter") : Can, 12, options, NoScrips);
        Assert.Equal(DeliveryKind.Gather, plan.Deliveries.Single().Kind);
    }

    [Fact]
    public void ClientsThatCantTakeDeliveriesAreSkippedWithTheReason()
    {
        var weeks = new[] { Week(1, 3), Week(2, 3), Week(3, 3, used: 6) };
        var plan = DeliveryPlanner.Plan(weeks, w => w.Client.Id == 1 ? "story quest first" : null,
            (w, _) => w.Client.Id == 2 ? DeliveryAbility.No("needs a level 80 crafter") : Can, 12, Options(DeliveryGoal.RankUp), NoScrips);
        Assert.Empty(plan.Deliveries);
        Assert.Contains(plan.Skipped, s => s.Client.Id == 1 && s.Why == "story quest first");
        Assert.Contains(plan.Skipped, s => s.Client.Id == 2 && s.Why == "needs a level 80 crafter");
        Assert.Contains(plan.Skipped, s => s.Client.Id == 3 && s.Why == "done for this week");
    }

    [Fact]
    public void UntickedClientsAreLeftOut()
    {
        var plan = DeliveryPlanner.Plan(new[] { Week(1, 5), Week(2, 5) }, _ => null, (_, _) => Can, 12, Options(DeliveryGoal.Scrips, false, 2), NoScrips);
        Assert.Equal(2u, plan.Deliveries.Single().Client.Id);
    }

    [Fact]
    public void TheScripCapCutsDeliveriesUnlessRankingUpAnyway()
    {
        var held = new Dictionary<byte, int> { [2] = 3700 };
        var capped = DeliveryPlanner.Plan(new[] { Week(1, 3) }, _ => null, (_, _) => Can, 12, Options(DeliveryGoal.RankUp), held);
        // Tier 0 pays 110: two fit under 4,000.
        Assert.Equal(2, capped.Count);
        var anyway = DeliveryPlanner.Plan(new[] { Week(1, 3) }, _ => null, (_, _) => Can, 12, Options(DeliveryGoal.RankUp, true), held);
        Assert.Equal(6, anyway.Count);
        var full = DeliveryPlanner.Plan(new[] { Week(1, 5) }, _ => null, (_, _) => Can, 12, Options(DeliveryGoal.Scrips), new Dictionary<byte, int> { [2] = 3990 });
        Assert.Empty(full.Deliveries);
        Assert.Contains(full.Skipped, s => s.Why.Contains("cap"));
    }

    [Fact]
    public void OtherGoalsUseTheBestReliableTier()
    {
        var plan = DeliveryPlanner.Plan(new[] { Week(1, 5) }, _ => null, (_, _) => new DeliveryAbility(true, 1, 8), 12, Options(DeliveryGoal.Gil), NoScrips);
        Assert.Equal(1, plan.Deliveries.Single().Tier);
        Assert.Equal(60, plan.Deliveries.Single().Collectability);
    }

    [Theory]
    [InlineData(DeliveryGoal.RankUp)]
    [InlineData(DeliveryGoal.Scrips)]
    [InlineData(DeliveryGoal.Gil)]
    [InlineData(DeliveryGoal.Achievements)]
    public void AllGoalsCanHandInAtTheCapOnlyWithTheGeneralOptIn(DeliveryGoal goal)
    {
        var clients = new[] { TitleWeek(1, 145, used: 4) };
        var held = new Dictionary<byte, int> { [2] = 4000 };
        var rankOnly = Options(goal, anyway: true);
        DeliveryPlan Plan(DeliveryOptions options, int left) =>
            DeliveryPlanner.Plan(clients, _ => null, (_, _) => Can, left, options, held);

        Assert.Equal(0, Plan(rankOnly, 12).Count);
        var all = rankOnly with { HandInLosingScrips = true, DeliverAnywayWhileRanking = false };
        Assert.Equal(2, Plan(all, 12).Count);
        Assert.Equal(1, Plan(all, 1).Count);
        Assert.Equal(0, Plan(all, 0).Count);
    }

    [Theory]
    [InlineData(DeliveryGoal.RankUp, DeliveryKind.Craft, 2, 6)]
    [InlineData(DeliveryGoal.Scrips, DeliveryKind.Gather, 4, 7)]
    [InlineData(DeliveryGoal.Gil, DeliveryKind.Craft, 2, 6)]
    [InlineData(DeliveryGoal.Achievements, DeliveryKind.Gather, 4, 7)]
    public void OrangeScripsOnlyLimitJobsThatEarnThem(DeliveryGoal goal, DeliveryKind kind, byte purple, byte orange)
    {
        var reward = Pay(150, 1000, currency: purple) with { SecondCurrency = orange, Second = new[] { 70, 70, 70 } };
        var client = TitleWeek(1, 145) with { Requests = new[] { Req(kind, reward) } };
        var held = new Dictionary<byte, int> { [orange] = 3930 };
        DeliveryPlan Plan(bool earnsOrange, bool allowLoss) => DeliveryPlanner.Plan(new[] { client }, _ => null,
            (_, _) => Can with { EarnsSecondCurrency = earnsOrange }, 3, Options(goal) with { HandInLosingScrips = allowLoss }, held);

        Assert.Equal(1, Plan(true, false).Count);
        Assert.Equal(3, Plan(true, true).Count);
        Assert.Equal(3, Plan(false, false).Count);
    }

    [Fact]
    public void ScripPreviewCountsOnlyWhatFitsAcrossAllClientsSharingTheCurrency()
    {
        var held = new Dictionary<byte, int> { [2] = 3940 };
        var plan = DeliveryPlanner.Plan(new[] { Week(1, 5, used: 5), Week(2, 5) }, _ => null, (_, _) => Can,
            3, Options(DeliveryGoal.Gil) with { HandInLosingScrips = true }, held);

        Assert.Equal(3, plan.Count);
        Assert.Equal(new[] { 60, 0 }, plan.Deliveries.Select(d => d.ScripsKept));
    }

    [Theory]
    [InlineData(0, 99, false, false)]
    [InlineData(0, 100, true, true)]
    [InlineData(80, 79, false, false)]
    [InlineData(80, 80, false, true)]
    public void TheHandInJobsLevelDeterminesTheSecondScripReward(byte minimum, int level, bool levelCap, bool expected)
    {
        var reward = Pay(150, 1000) with { SecondCurrency = 6, MinLevelForSecondReward = minimum };
        Assert.Equal(expected, reward.PaysSecondCurrency(level, levelCap));
    }

    [Theory]
    [InlineData(DeliveryGoal.RankUp, 70, 0)]
    [InlineData(DeliveryGoal.Scrips, 50, 1)]
    [InlineData(DeliveryGoal.Gil, 50, 1)]
    public void TheCapUsesTheCollectabilityOfTheCopyAlreadyInTheBags(DeliveryGoal goal, int stock, int count)
    {
        var reward = Pay(150, 1000) with { Second = [70, 80, 90] };
        var week = Week(1, 3) with { Requests = [Req(DeliveryKind.Craft, reward)] };
        var plan = DeliveryPlanner.Plan([week], _ => null,
            (_, _) => Can with { EarnsSecondCurrency = true, BagCollectabilities = [stock] },
            1, Options(goal), new Dictionary<byte, int> { [6] = 3920 });
        Assert.Equal(count, plan.Count);
    }

    [Fact]
    public void AtTheCapTheScripsGoalUsesPayingClientsBeforeSpendingTheRestOfTheWeek()
    {
        var crafting = Week(1, 5) with { Requests = [Req(DeliveryKind.Craft, Pay(300, 1000), bonus: true)] };
        var gathering = Week(2, 5, used: 4) with { Requests = [Req(DeliveryKind.Gather, Pay(200, 1000, currency: 4))] };
        var held = new Dictionary<byte, int> { [2] = 4000 };
        var options = Options(DeliveryGoal.Scrips) with { HandInLosingScrips = true };
        DeliveryPlan Plan(int left) => DeliveryPlanner.Plan([crafting, gathering], _ => null, (_, _) => Can, left, options, held);

        var last = Assert.Single(Plan(1).Deliveries);
        Assert.Equal((2u, 200), (last.Client.Id, last.ScripsKept));
        var week = Plan(4);
        Assert.Equal(4, week.Count);
        Assert.Equal(400, week.Deliveries.Sum(d => d.ScripsKept));
    }

    [Theory]
    [InlineData(3850, 100, 150)]
    [InlineData(3760, 100, 200)]
    [InlineData(3680, 200, 200)]
    public void WhenTwoClientsShareAPurseKeepTheOtherPayingRequestAvailable(int held, int gatheringReward, int craftingKept)
    {
        var flex = Week(1, 5, used: 5) with { Requests = [
            Req(DeliveryKind.Craft, Pay(300, 1000), bonus: true),
            Req(DeliveryKind.Gather, Pay(gatheringReward, 1000, currency: 4))] };
        var craft = Week(2, 5, used: 5) with { Requests = [Req(DeliveryKind.Craft, Pay(200, 1000))] };
        DeliveryPlan Plan(int left) => DeliveryPlanner.Plan([flex, craft], _ => null, (_, _) => Can, left,
            Options(DeliveryGoal.Scrips) with { HandInLosingScrips = true }, new Dictionary<byte, int> { [2] = held });
        Assert.Equal(flex.Client.Id, Assert.Single(Plan(1).Deliveries).Client.Id);
        var plan = Plan(2);
        Assert.Equal(2, plan.Count);
        Assert.Equal(new Dictionary<byte, int> { [2] = craftingKept, [4] = gatheringReward }, plan.ScripsKept());
    }

    [Fact]
    public void AClientsOtherRequestCanPayScripsWhenTheBonusPurseIsFull()
    {
        var week = Week(1, 5) with { Requests = [
            Req(DeliveryKind.Craft, Pay(300, 1000), bonus: true),
            Req(DeliveryKind.Gather, Pay(200, 1000, currency: 4))] };
        var plan = DeliveryPlanner.Plan([week], _ => null, (_, _) => Can, 2,
            Options(DeliveryGoal.Scrips) with { HandInLosingScrips = true }, new Dictionary<byte, int> { [2] = 4000 });
        var pick = Assert.Single(plan.Deliveries);
        Assert.Equal((DeliveryKind.Gather, 400), (pick.Kind, pick.ScripsKept));
    }

    [Fact]
    public void TheNextAllowanceUsesTheBalancesAfterEarlierHandInsIncludingOrange()
    {
        var craft = Pay(200, 1000) with { Second = [100, 100, 100] };
        var gather = Pay(200, 1000, currency: 4) with { SecondCurrency = 7, Second = [70, 70, 70] };
        var first = Week(1, 5) with { Requests = [Req(DeliveryKind.Craft, craft, bonus: true)] };
        var second = Week(2, 5) with { Requests = [Req(DeliveryKind.Gather, gather)] };
        var held = new Dictionary<byte, int> { [2] = 4000, [4] = 4000, [6] = 3900 };
        var plan = DeliveryPlanner.Plan([first, second], _ => null, (_, _) => Can with { EarnsSecondCurrency = true },
            3, Options(DeliveryGoal.Scrips) with { HandInLosingScrips = true }, held);
        Assert.Equal(new[] { (1u, 1), (2u, 2) }, plan.Deliveries.Select(d => (d.Client.Id, d.Count)));
        Assert.Equal(new Dictionary<byte, int> { [6] = 100, [7] = 140 }, plan.ScripsKept());
    }

    [Fact]
    public void WhenOnePurseFillsAClientCanTakeTheOtherKindWithinTheirRemainingAllowance()
    {
        var client = Week(1, 5, used: 4) with { Requests = [
            Req(DeliveryKind.Craft, Pay(300, 1000), bonus: true),
            Req(DeliveryKind.Gather, Pay(200, 1000, currency: 4))] };
        var plan = DeliveryPlanner.Plan([client], _ => null, (_, _) => Can, 12,
            Options(DeliveryGoal.Scrips) with { HandInLosingScrips = true }, new Dictionary<byte, int> { [2] = 3700 });
        Assert.Equal(new[] { (DeliveryKind.Craft, 1), (DeliveryKind.Gather, 1) }, plan.Deliveries.Select(d => (d.Kind, d.Count)));
        Assert.Equal(new Dictionary<byte, int> { [2] = 300, [4] = 200 }, plan.ScripsKept());
    }

    [Fact]
    public void AComponentVendorIsWalkedToWhereItStandsAndFromTheClientOnlyWhenThatIsntKnown()
    {
        var client = new Vector2(66, 60);
        var stand = new NpcPlace(886, new Vector2(149.4f, 68.4f), 12f);
        Assert.Equal(stand, DeliveryPlanner.VendorSpot(886, client, stand));
        Assert.Equal(new NpcPlace(886, client), DeliveryPlanner.VendorSpot(886, client, stand with { Territory = 820 }));
        Assert.Equal(new NpcPlace(886, client), DeliveryPlanner.VendorSpot(886, client, null));
    }

    [Fact]
    public void TheVisitUsesTheJobWhoseScripRewardWasBudgeted()
    {
        var plan = DeliveryPlanner.Plan([Week(1, 5)], _ => null, (_, _) => Can, 1, Options(DeliveryGoal.Gil), NoScrips);
        var handIn = Assert.Single(plan.Deliveries);
        Assert.True(handIn.CanHandInAs(Can.ClassJob, handIn.Client.LevelUnlock));
        Assert.False(handIn.CanHandInAs(Can.ClassJob, handIn.Client.LevelUnlock - 1));
        Assert.False(handIn.CanHandInAs(16, 100));
    }
}
