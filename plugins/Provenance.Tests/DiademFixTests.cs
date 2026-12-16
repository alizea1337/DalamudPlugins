using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class DiademFixTests
{
    [Fact]
    public void TheScoreMustArriveInsideTheSettlementWindow()
    {
        var start = DateTime.UtcNow;
        var check = new SkywardCheck(start, before: 31);
        Assert.Equal(ScoreResult.Retry, check.Poll(start.AddSeconds(3), 31));
        Assert.Equal(ScoreResult.NoIncrease, check.Poll(start.AddSeconds(16), 32));
        Assert.Equal(31, check.Last);
        Assert.Equal(ScoreResult.Blocked, new SkywardCheck(start).Poll(start.AddSeconds(16), 32));
    }

    [Fact]
    public void AutoHookCanPauseAtFishingTimeButMustBeOffBeforeCasting()
    {
        var hook = new OtherPluginState { AutoHook = true, AutoHookOn = true };
        Assert.Null(SkywardPlan.AutoHookProblem(hook, default));
        Assert.NotNull(SkywardPlan.AutoHookProblem(hook, default, beforeCast: true));
        Assert.Null(SkywardPlan.AutoHookProblem(hook with { AutoHookOn = false }, default, beforeCast: true));
        Assert.NotNull(SkywardPlan.AutoHookProblem(hook with { AutoHookOn = null }, default));
        Assert.NotNull(SkywardPlan.AutoHookProblem(hook, new(true, false, AutoHookStuck: true)));
        Assert.Null(SkywardPlan.AutoHookProblem(default, default, beforeCast: true));
    }

    [Fact]
    public void ALoadedTitleReplyHasTimeToBeReadBeforeTheNextScoreRequest()
    {
        var slot = new AchievementProgressSlot();
        object titles = new(), score = new();
        Assert.True(slot.Sent(titles, 0));
        Assert.False(slot.Sent(score, 10));
        Assert.False(slot.Sent(score, 500));
        Assert.False(slot.Sent(score, 610)); // Even a late title poll still owns its reply.
        slot.Release(titles);
        Assert.True(slot.Sent(score, 620));
        slot.Release(score);
        Assert.True(slot.Sent(titles, 630));
        Assert.False(slot.Sent(score, 640));
    }

    [Fact]
    public void ALoadingOwnerCanKeepAnOrderAliveWithoutTakingGameActions()
    {
        var now = DateTime.UtcNow;
        var trip = new Trip();
        var order = new DiademOrder(new(42, 1), trip, () => true, () => true, () => null);
        order.OwnerWaiting(now.AddSeconds(25));
        order.Observe(now.AddSeconds(42));
        Assert.Equal(DiademResult.Working, order.Result);
        Assert.True(trip.Active);
        order.Observe(now.AddSeconds(56));
        Assert.Equal(DiademResult.Interrupted, order.Result);

        var loading = new DiademOrder(new(42, 1), new Trip(), () => true, () => false, () => null);
        loading.OwnerWaiting(now.AddSeconds(121));
        loading.Observe(now.AddSeconds(121));
        Assert.Equal(DiademResult.Unavailable, loading.Result);
        Assert.Contains("bags", loading.Status);
    }

    [Fact]
    public void AReservedReceiptCannotRepeatByLosingAndRegainingOneFreeCopy()
    {
        var progress = new ApprovedProgress(2, 0);
        Assert.Null(progress.Record(5, free: 1));
        Assert.Null(progress.Record(5, free: 0));
        Assert.NotNull(progress.Record(5, free: 1));
    }

    [Fact]
    public void AnEmptyMeasuredReceiptMustWaitForTheWholeRawStackAndTheFullWindow()
    {
        var now = DateTime.UtcNow;
        var receipt = new InspectionReceipt(30, 2, 10, now);
        Assert.Null(receipt.Measured(20, 2, now.AddSeconds(11)));
        Assert.Equal(0, receipt.Measured(20, 2, now.AddSeconds(12)));
        Assert.Equal(-1, receipt.Measured(21, 2, now.AddSeconds(12)));
    }

    [Fact]
    public void OrdinarySuppliesUseTheHostedPlansStockFishingAndGilRules()
    {
        var catalog = new FakeCatalog();
        var recipe = catalog.AddRecipe(910, Job.Carpenter, 80, 1, (FakeCatalog.Trout, 1), (FakeCatalog.FancyDye, 1));
        var stock = new Dictionary<uint, int>();
        string? Check(long gil) => SkywardPlan.SupplyProblem(Planner.CraftOnce(recipe, catalog, stock, new()),
            catalog, gil, false, "Fisher isn't ticked");
        Assert.Equal("Fisher isn't ticked", Check(5000));
        stock[FakeCatalog.Trout] = 1;
        Assert.NotNull(Check(4999));
        Assert.Null(Check(5000));
        catalog.SetSources(FakeCatalog.FancyDye, default);
        Assert.Contains("Fancy Dye", Check(5000));
    }

    [Fact]
    public void SkipsAreSeparateFromScoresAndDoNotPreventOtherClasses()
    {
        uint[] jobs = [8, 9, 10, 16, 18];
        var scores = new Dictionary<uint, int> { [9] = 100, [16] = 50 };
        var skipped = new Dictionary<uint, string> { [8] = "gear", [10] = "ingredients", [16] = "materials" };
        Assert.Equal(18u, SkywardPlan.Next(jobs, scores, 100, skipped));
        skipped[18] = "bait";
        Assert.Null(SkywardPlan.Next(jobs, scores, 100, skipped));
        Assert.False(scores.ContainsKey(8));
        Assert.Equal(50, scores[16]);
        Assert.True(SkywardPlan.UsesJournal(jobs));
        Assert.False(SkywardPlan.UsesJournal([16, 17, 18]));
    }

    [Theory]
    [InlineData(false, 10, true, false)]
    [InlineData(true, 0, true, false)]
    [InlineData(true, 10, false, false)]
    [InlineData(true, 10, true, true)]
    public void ARecipeThatNeedsFishCompetesOnlyWhenFishingIsSetUp(bool ticked, int bait, bool hookReady, bool usable)
    {
        var fish = new DiademTarget(42, "Fish", 18, 80, 0, 100);
        var problem = SkywardPlan.FishingProblem(fish, ticked, bait, hookReady ? null : "AutoHook");
        Assert.Equal(usable, problem == null);
        SkywardOption[] choices = [new(1, 200, 1, 20), new(2, 100, 1, 20)];
        var refused = new HashSet<uint>();
        if (problem != null) refused.Add(1);
        Assert.Equal(usable ? 1u : 2u, SkywardPlan.Best(choices, 0, refused)?.Id);
        refused.Add(1);
        Assert.Equal(2u, SkywardPlan.Best(choices, 0, refused)?.Id);
        Assert.Null(SkywardPlan.FishingProblem(fish with { Job = 16, Bait = 0 }, false, 0, "AutoHook"));
    }

    [Fact]
    public void ARequestThatStaysLoadedCanReturnAnUnchangedScore()
    {
        var same = new SkywardReply(70, 32, 90);
        var read = new SkywardRead(123, new(70, 10, 40, 90), same);
        Assert.Null(read.Accept(123, same, 999));
        read.RequestStarted(loadedAt: 1000);
        Assert.Null(read.Accept(123, same, 1000));
        Assert.Equal(32, read.Accept(123, same, 1800));
        Assert.Null(read.Accept(124, same, 1800));
        Assert.Null(read.Accept(123, same with { Id = 71 }, 1800));
    }

    [Fact]
    public void TheScoreCanRiseOnALaterReadButHasABoundedWait()
    {
        var now = DateTime.UtcNow;
        var check = new SkywardCheck(now, before: 15);
        Assert.Equal(ScoreResult.Retry, check.Poll(now, 15));
        Assert.Equal(ScoreResult.Wait, check.Poll(now.AddSeconds(1), null));
        Assert.Equal(ScoreResult.Retry, check.Poll(now.AddSeconds(4), 14));
        Assert.Equal(ScoreResult.Confirmed, check.Poll(now.AddSeconds(13), 16));

        var unchanged = new SkywardCheck(now, before: 15);
        Assert.Equal(ScoreResult.Retry, unchanged.Poll(now.AddSeconds(1), 15));
        Assert.Equal(ScoreResult.NoIncrease, unchanged.Poll(now.AddSeconds(15), null));
        Assert.Equal(15, unchanged.Last);
        Assert.Equal(ScoreResult.Blocked, new SkywardCheck(now, 15).Poll(now.AddSeconds(15), null));
        Assert.Equal(ScoreResult.Confirmed, new SkywardCheck(now, 90, 90).Poll(now, 90));
        Assert.Equal(ScoreResult.Confirmed, new SkywardCheck(now).Poll(now, 0));
    }

    [Fact]
    public void PreviewWaitsForATickedEligibleClassThatIsDue()
    {
        var refresh = new long[19];
        refresh[8] = 10000;
        Assert.Equal(18u, SkywardPlan.Preview([8, 9, 18], job => job == 9 ? 79 : 80, refresh, 7000));
        Assert.Equal(0u, SkywardPlan.Preview([8, 9], job => job == 9 ? 79 : 80, refresh, 7000));
        Assert.Equal(8u, SkywardPlan.Preview([8, 18], _ => 80, refresh, 10000));
    }

    [Theory]
    [InlineData(10, false, false, 10)]
    [InlineData(10, true, false, 10)]
    [InlineData(10, true, true, 10)]
    [InlineData(6, false, true, 0)]
    [InlineData(6, true, false, 0)]
    [InlineData(6, true, true, 1)]
    public void TheCapIncludesHeldVouchersEvenWhenPlayIsOff(int balance, bool earned, bool play, int expected)
        => Assert.Equal(expected, KupoFortune.SkywardDraws(balance, earned, play));

    [Fact]
    public void ApprovedProgressUsesTheSettledReceiptAndOnlyFreeCopies()
    {
        var now = DateTime.UtcNow;
        var receipt = new InspectionReceipt(30, 2, 10, now);
        Assert.Null(receipt.Measured(20, 6, now.AddSeconds(1)));
        Assert.Equal(4, receipt.Measured(20, 6, now.AddSeconds(12)));
        Assert.Equal(-1, receipt.Measured(18, 8, now.AddSeconds(12)));
        var progress = new ApprovedProgress(wanted: 7, freeAtStart: 2);
        Assert.Null(progress.Record(4, free: 5));
        Assert.Equal(3, progress.Received);
        Assert.Equal(4, progress.Missing);
        Assert.Null(progress.Record(7, free: 12));
        Assert.Equal(0, progress.Missing);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void RepeatedInspectionsWithoutUsableOutputRefuseTheOrder(int output)
    {
        var progress = new ApprovedProgress(1, 0);
        Assert.Null(progress.Record(output, free: 0));
        Assert.NotEmpty(progress.Record(output, free: 0)!);
        Assert.Equal(0, progress.Received);
    }

    private sealed class Trip : IDiademTrip
    {
        public bool Active { get; private set; } = true;
        public string Status => "gathering";
        public string? Failure => null;
        public int Received => 1;
        public void Tick() => Active = false;
        public void Stop(bool now) => Active = false;
    }

    [Fact]
    public void BagsCanLoadBeforeARequestStartsAndAnAbandonedRequestIsReleased()
    {
        var ready = false;
        var working = true;
        var trip = new Trip();
        var starts = 0;
        var order = new DiademOrder(new(42, 1), trip, () => working, () => ready, () => { starts++; return null; });
        order.Tick();
        Assert.Equal(DiademResult.Working, order.Result);
        Assert.Equal(0, starts);
        ready = true;
        order.Tick();
        Assert.Equal(1, starts);
        order.Observe(DateTime.UtcNow.AddSeconds(40));
        Assert.False(trip.Active);
        Assert.Equal(DiademResult.Interrupted, order.Result);

        working = false;
        var gone = new DiademOrder(new(42, 1), new Trip(), () => working, () => ready, () => "should never start");
        Assert.Equal(DiademResult.Interrupted, gone.Result);
        var absent = IDiademSupply.Unloaded.GatherFor(null!, new(42, 1));
        Assert.Equal(DiademResult.Unavailable, absent.Result);
        Assert.Contains("isn't loaded", absent.Status);
    }

    [Fact]
    public void SkywardTiersFollowTheClassAndKeyEvenWhenSheetRowsMove()
    {
        SkywardAchievement[] rows = [
            new(11, 831, 49, 0, 0), // the Duty category uses the same key
            new(12, 432, 28, 13, 1), // another achievement identifies this category's class
            new(13, 832, 29, 0, 10), new(14, 832, 29, 0, 60), new(15, 832, 29, 14, 900),
            new(70, 831, 28, 13, 900),
            new(21, 831, 28, 0, 10),
            new(55, 831, 28, 0, 60)];
        var tiers = SkywardTiers.Find(rows);
        Assert.Equal(new SkywardTiers(70, 10, 60, 900), tiers[12]);
        Assert.Empty(SkywardTiers.Find(rows[..^1]));
        Assert.Empty(SkywardTiers.Find([.. rows, rows[^1] with { Id = 200 }]));
        rows[^3] = rows[^3] with { ClassCategory = 9 };
        Assert.Empty(SkywardTiers.Find(rows));
    }

    [Fact]
    public void OldDiademPointsCannotSupplyAnItemOrDisplaceACurrentNode()
    {
        var old = new DiademNode(33843, 803, 16, 0, [new(11, 80)], [new(1, 0, 0)], Territory: 901);
        var current = new DiademNode(33644, 786, 16, 0, [new(11, 80)], [new(20, 0, 0)]);
        var target = new DiademTarget(11, "Jade", 16, 80, 0, 0);
        var route = new DiademNodes(new HashSet<uint>());
        Assert.Null(route.Choose([old], target, 80, 0, default, new() { [33843] = default }));
        Assert.Equal(33644u, route.Choose([old, current], target, 80, 0, default, [])?.Node.Point);
    }
}
