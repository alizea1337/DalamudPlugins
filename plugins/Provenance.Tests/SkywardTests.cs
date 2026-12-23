using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Run;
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
    public void ARunThatReachedNoTargetSaysItStoppedAndWhyInsteadOfFinished()
    {
        var none = SkywardPlan.EndingWithSkips(1, new Dictionary<uint, string> { [16] = "Enter the Diadem before gathering." });
        Assert.DoesNotContain("finished", none);
        Assert.Contains("Enter the Diadem before gathering.", none);
        var some = SkywardPlan.EndingWithSkips(3, new Dictionary<uint, string> { [16] = "No gearset." });
        Assert.Contains("2 of 3", some);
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
    public void TheEstimatedItemCountRoundsUpToReachTheTarget()
    {
        Assert.Equal(1400, SkywardPlan.ItemsToTarget(349_802, 250)); // 1399.2 items
        Assert.Equal(4, SkywardPlan.ItemsToTarget(100, 25));
        Assert.Equal(1, SkywardPlan.ItemsToTarget(1, 2520));
        Assert.Equal(0, SkywardPlan.ItemsToTarget(0, 250));
        Assert.Equal(0, SkywardPlan.ItemsToTarget(-5, 250));
        Assert.Equal(0, SkywardPlan.ItemsToTarget(100, 0));
    }

    // 100 points and 50 Potkin scrips a craft, with one Diadem material.
    private static CraftCost Craft(int amount, int batch = 10, int scrips = 30, uint id = 1, int points = 100, int potkin = 50, uint material = 1,
        int inBags = 0)
        => new(id, points, potkin, [new CraftMaterial(material, amount, batch, scrips, inBags)]);

    private static int CraftBatch(CraftCost cost, int shortfall, int scrips, int freeSlots, int reserve)
        => SkywardPlan.CraftMix([cost], shortfall, scrips, freeSlots, reserve) is [var only] ? only.Crafts : 0;

    [Fact]
    public void CraftBatchStopsAtTheScoreSlotsAndScripRoom()
    {
        Assert.Equal(3, CraftBatch(Craft(10), 250, 0, 60, 5));            // score: 2.5 crafts
        Assert.Equal(6, CraftBatch(Craft(10), 10_000, 9_500, 60, 5));      // scrip room: 500 / (50 + 30)
        Assert.Equal(7, CraftBatch(Craft(14, 1), 10_000, 0, 60, 5));       // 100 raw items a visit
        Assert.Equal(1, CraftBatch(Craft(130), 10_000, 0, 60, 5));         // one craft may exceed it
        // Inspection sets are counted over the whole batch: 2 a craft in sets of 10 is 50 crafts, not 10.
        Assert.Equal(50, CraftBatch(Craft(2), 10_000, 0, 60, 5));
        // Bag slots: the raw and approved stacks of each material and the one collectable in hand, whatever the count.
        Assert.Equal(10, CraftBatch(Craft(10), 10_000, 0, 8, 5));
        Assert.Equal(0, CraftBatch(Craft(10), 10_000, 0, 7, 5));
        Assert.Equal(20, CraftBatch(new CraftCost(1, 100, 50, []), 2_000, 0, 60, 5)); // nothing to gather
        Assert.Equal(0, CraftBatch(Craft(10), 0, 0, 60, 5));
        Assert.Equal(0, CraftBatch(Craft(10), 10_000, 9_950, 60, 5));
        Assert.Equal(0, CraftBatch(Craft(10), 10_000, 10_200, 60, 5));
        Assert.Equal(0, CraftBatch(Craft(10, points: 0), 10_000, 0, 60, 5));
        // Approved items already in the bags need no gathering, inspection or new stacks.
        Assert.Equal(3, CraftBatch(Craft(40, inBags: 40), 10_000, 0, 60, 5));
        Assert.Equal(1, CraftBatch(Craft(40, inBags: 40), 10_000, 0, 6, 5)); // one slot: the collectable only
    }

    [Fact]
    public void HeldRawItemsAreInspectedInWholeSetsWithinTheScripRoom()
    {
        Assert.Equal(30, SkywardPlan.HeldInspection(held: 34, batch: 10, scripsPerSet: 30, scripBalance: 0));
        Assert.Equal(20, SkywardPlan.HeldInspection(held: 34, batch: 10, scripsPerSet: 30, scripBalance: 9_940));
        Assert.Equal(0, SkywardPlan.HeldInspection(held: 9, batch: 10, scripsPerSet: 30, scripBalance: 0));
        Assert.Equal(0, SkywardPlan.HeldInspection(held: 30, batch: 10, scripsPerSet: 30, scripBalance: 9_990));
        Assert.Equal(0, SkywardPlan.HeldInspection(held: 30, batch: 0, scripsPerSet: 30, scripBalance: 0));
    }

    [Fact]
    public void ABatchFillsTheVisitWithFurtherRecipesInTheGivenOrder()
    {
        CraftCost best = Craft(40), next = Craft(20, scrips: 20, id: 2, points: 60, potkin: 40, material: 2),
            inStock = new(3, 90, 40, []), shared = Craft(10, id: 4, points: 60, potkin: 40);
        CraftCost[] ordered = [best, next, inStock];
        // 2 of the first fill 80 of the 100 raw items; the 20 left fit one of the second. No visit needed for the third.
        Assert.Equal([(1u, 2), (2u, 1)], SkywardPlan.CraftMix(ordered, 1_000, 0, 50, 5));
        // The first recipe alone reaches the target.
        Assert.Equal([(1u, 2)], SkywardPlan.CraftMix(ordered, 150, 0, 50, 5));
        // The scrip room is shared: 400 fits two of the first (2 x 50 + 8 sets x 30) and none of the second.
        Assert.Equal([(1u, 2)], SkywardPlan.CraftMix(ordered, 1_000, 9_600, 50, 5));
        // So are the bag slots: the second material needs two more.
        Assert.Equal([(1u, 2)], SkywardPlan.CraftMix(ordered, 1_000, 0, 9, 5));
        Assert.Empty(SkywardPlan.CraftMix(ordered, 1_000, 0, 7, 5));
        // A recipe on the same material needs no more slots, and the sets are counted jointly.
        Assert.Equal([(1u, 2), (4u, 2)], SkywardPlan.CraftMix([best, shared], 1_000, 0, 8, 5));
        Assert.Empty(SkywardPlan.CraftMix(ordered, 0, 0, 50, 5));
    }

    [Fact]
    public void TheChosenDeliveryLeadsTheBatchAndTheRestFollowByPointsPerCraft()
    {
        CraftCost[] costs = [new(1, 60, 1, []), new(2, 100, 1, []), new(3, 80, 1, []), new(4, 80, 1, [])];
        Assert.Equal([1u, 2u, 3u, 4u], SkywardPlan.BatchOrder(costs, 1).Select(c => c.Id));
        Assert.Equal([3u, 2u, 4u, 1u], SkywardPlan.BatchOrder(costs, 3).Select(c => c.Id));
    }

    [Fact]
    public void TheBatchsPlannedCraftsAreMadeBeforeAnotherVisit()
    {
        // 102 is quicker per hour, but 101's materials are in the bags from the batch.
        SkywardOption[] options = [new(101, 200, 1, 160), new(102, 150, 1, 80), new(103, 300, 1, 100), new(104, 300, 1, 50)];
        var left = new Dictionary<uint, int> { [101] = 2, [103] = 1, [104] = 0 };
        Assert.Equal([101u], SkywardPlan.BatchPool(options, left, needsVisit: new HashSet<uint> { 103 }).Select(o => o.Id));
        // A recipe whose planned crafts are made doesn't take the next one's materials.
        Assert.Equal([101u, 103u], SkywardPlan.BatchPool(options, left, needsVisit: new HashSet<uint>()).Select(o => o.Id));
        // Once every planned craft needs another visit, all deliveries compete again.
        Assert.Equal(4, SkywardPlan.BatchPool(options, left, needsVisit: new HashSet<uint> { 101, 103 }).Count);
        Assert.Equal(4, SkywardPlan.BatchPool(options, new Dictionary<uint, int>(), needsVisit: new HashSet<uint>()).Count);
    }

    [Fact]
    public void OneVisitGathersEveryMaterialThenTheLastLeavesAndTheHeldOnesAreInspected()
    {
        DiademRequest log = new(1, 25, Inspected: true), wheat = new(2, 10, Inspected: true), cotton = new(3, 7, Inspected: true);
        var batches = new Dictionary<uint, int> { [1] = 10, [2] = 10, [3] = 5 };
        var none = new Dictionary<uint, int>();
        // One material is the plain inspected request it always was.
        Assert.Equal([log], SkywardPlan.VisitOrder([(1u, log)], id => batches[id], id => 0).Select(v => v.Need));
        var order = SkywardPlan.VisitOrder([(1u, log), (2u, wheat), (3u, cotton)], id => batches[id], id => 0).Select(v => v.Need).ToArray();
        Assert.Equal([
            new DiademRequest(1, 30, Stay: true), new DiademRequest(2, 10, Stay: true), // whole sets, stay in the Diadem
            cotton,                                                                     // gathers, leaves and inspects
            log with { Held = 30 }, wheat with { Held = 10 },                           // inspected, not gathered again
        ], order);
    }

    [Fact]
    public void RawItemsLeftFromAnEarlierVisitAreInspectedNotGatheredAgain()
    {
        DiademRequest log = new(1, 25, Inspected: true), wheat = new(2, 10, Inspected: true), cotton = new(3, 7, Inspected: true);
        var batches = new Dictionary<uint, int> { [1] = 10, [2] = 10, [3] = 5 };
        var held = new Dictionary<uint, int> { [1] = 40, [2] = 4 };
        var order = SkywardPlan.VisitOrder([(1u, log), (2u, wheat), (3u, cotton)], id => batches[id], id => held.GetValueOrDefault(id))
            .Select(v => v.Need).ToArray();
        Assert.Equal([
            new DiademRequest(2, 6, Stay: true),       // only the rest of the wheat
            cotton,                                    // gathers, leaves and inspects
            log with { Held = 30 }, wheat with { Held = 10 },
        ], order);
        // Everything held: nothing to gather, only inspections.
        held = new() { [1] = 30, [2] = 10, [3] = 10 };
        Assert.Equal([log with { Held = 30 }, wheat with { Held = 10 }, cotton with { Held = 10 }],
            SkywardPlan.VisitOrder([(1u, log), (2u, wheat), (3u, cotton)], id => batches[id], id => held.GetValueOrDefault(id)).Select(v => v.Need));
        // Some held for the material that is gathered last: it counts them and gathers the rest.
        held = new() { [3] = 5 };
        Assert.Equal([cotton with { Held = 5 }],
            SkywardPlan.VisitOrder([(3u, cotton)], id => batches[id], id => held.GetValueOrDefault(id)).Select(v => v.Need));
    }

    [Fact]
    public void TheCraftingPreviewTakesTheHighestRewardTheClassCanDeliverAtItsLevel()
    {
        static RestorationSupply Row(uint id, uint job, int level, int max, int points)
            => new(id, id + 1000, $"r{id}", job, level, max, 1, 2, 3, 4, 5, 6) { HighPoints = points };
        RestorationSupply[] rows = [Row(1, 8, 80, 89, 100), Row(2, 8, 80, 89, 150), Row(3, 8, 90, 90, 400), Row(4, 9, 80, 90, 900), Row(5, 8, 80, 89, 150)];
        Assert.Equal(2u, SkywardPlan.PreviewSupply(rows, 8, 85)?.RecipeId);
        Assert.Equal(3u, SkywardPlan.PreviewSupply(rows, 8, 90)?.RecipeId);
        Assert.Null(SkywardPlan.PreviewSupply(rows, 10, 90));
    }

    private static RestorationSupply Delivery(uint id, uint job = 8, int level = 80, int max = 89, int points = 100)
        => new(id, id + 1000, $"r{id}", job, level, max, 1, 2, 3, 4, 5, 6) { HighPoints = points };

    // The player's ticks on the score card: none ticked leaves every delivery to the run, as before the picker.
    [Fact]
    public void With_no_delivery_ticked_the_run_chooses_from_all_of_them()
    {
        RestorationSupply[] rows = [Delivery(1), Delivery(2), Delivery(3, job: 9)];
        Assert.Equal([1u, 2u], SkywardPlan.Deliveries(rows, 8, 85, []).Select(r => r.RecipeId));
    }

    [Fact]
    public void Ticked_deliveries_are_the_only_ones_the_run_crafts()
    {
        RestorationSupply[] rows = [Delivery(1), Delivery(2), Delivery(3), Delivery(4, job: 9)];
        Assert.Equal([1u, 3u], SkywardPlan.Deliveries(rows, 8, 85, [3, 1, 4]).Select(r => r.RecipeId));
    }

    // A tick saved at another level (or for a delivery the class has outgrown) doesn't leave the class with nothing.
    [Fact]
    public void Ticks_on_no_delivery_the_class_can_make_now_leave_the_choice_to_the_run()
    {
        RestorationSupply[] rows = [Delivery(1), Delivery(2), Delivery(3, level: 90, max: 90)];
        Assert.Equal([1u, 2u], SkywardPlan.Deliveries(rows, 8, 85, [3]).Select(r => r.RecipeId));
    }

    [Fact]
    public void The_crafting_preview_follows_the_ticked_deliveries()
    {
        RestorationSupply[] rows = [Delivery(1, points: 100), Delivery(2, points: 150)];
        Assert.Equal(1u, SkywardPlan.PreviewSupply(rows, 8, 85, [1])?.RecipeId);
    }

    [Fact]
    public void Unticking_one_delivery_keeps_the_others_and_ticking_it_again_returns_to_automatic()
    {
        var ticked = new List<uint> { 77 }; // another class's tick stays
        Assert.True(SkywardPlan.Toggle(ticked, [1, 2, 3], 2));
        Assert.Equal([77u, 1u, 3u], ticked);
        Assert.True(SkywardPlan.Toggle(ticked, [1, 2, 3], 2));
        Assert.Equal([77u], ticked);
    }

    [Fact]
    public void The_last_ticked_delivery_can_t_be_unticked()
    {
        var ticked = new List<uint> { 1 };
        Assert.False(SkywardPlan.Toggle(ticked, [1, 2], 1));
        Assert.Equal([1u], ticked);
        Assert.True(SkywardPlan.Toggle(ticked, [1, 2], 2));
        Assert.Empty(ticked);
    }

    [Fact]
    public void TheGatheringPreviewTakesTheMostPointsPerItemWithoutWeather()
    {
        DiademTarget[] targets = [new(1, "a", 16, 80, 0, 0), new(2, "b", 16, 80, 0, 0), new(3, "c", 16, 80, 133, 0),
            new(4, "d", 16, 90, 0, 0), new(5, "e", 17, 80, 0, 0), new(6, "f", 16, 80, 0, 0)];
        var points = new Dictionary<uint, int> { [1] = 10, [2] = 12, [3] = 100, [4] = 200, [5] = 300, [6] = 0 };
        var batches = new Dictionary<uint, int> { [1] = 5, [2] = 3, [3] = 1, [4] = 1, [5] = 1, [6] = 1 };
        Assert.Equal(2u, SkywardPlan.PreviewTarget(targets, 16, 85, id => points[id], id => batches[id])?.ItemId);
        Assert.Equal(4u, SkywardPlan.PreviewTarget(targets, 16, 90, id => points[id], id => batches[id])?.ItemId);
        Assert.Null(SkywardPlan.PreviewTarget(targets, 18, 90, id => points[id], id => batches[id]));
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
