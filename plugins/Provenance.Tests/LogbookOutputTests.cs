using System;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LogbookOutputTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [Theory]
    [InlineData(LogOutputAction.Craft, false)]
    [InlineData(LogOutputAction.Gather, true)]
    [InlineData(LogOutputAction.Rod, false)]
    [InlineData(LogOutputAction.Spear, true)]
    public void TheOwnedGainCanFinishWhenItsWorkerStopsBeforeTheReceipt(object kind, bool rawFirst)
    {
        var action = (LogOutputAction)kind;
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        var crafter = action == LogOutputAction.Craft ? 81ul : 0;
        bags[0] = new(7, true, 1, crafter);
        if (rawFirst) book.BagIncrease(0, 7, true, 1, Now, workingOn: action);
        else book.Observe(bags, Now, workingOn: _ => action);
        Assert.True(book.HasPendingOutputs);
        if (rawFirst) book.Observe(bags, Now.AddMilliseconds(10), workingOn: _ => null);
        else book.BagIncrease(0, 7, true, 1, Now.AddMilliseconds(10), workingOn: null);
        book.Produced(7, true, 1, Now.AddMilliseconds(20), crafter, action, ownsAction: false);
        Assert.Null(book.Next(_ => 0));
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Equal(new LogSaleSlot(0, 0, 7, true, 1, crafter), book.Next(_ => 0));
        Assert.False(book.HasPendingOutputs);
    }

    [Theory]
    [InlineData(LogOutputAction.Spear, true, 7, 1, 200)]
    [InlineData(LogOutputAction.Rod, false, 7, 1, 200)]
    [InlineData(LogOutputAction.Rod, true, 8, 1, 200)]
    [InlineData(LogOutputAction.Rod, true, 7, 2, 200)]
    [InlineData(LogOutputAction.Rod, true, 7, 1, 2100)]
    public void ALateCatchMustMatchTheOwnedActionQualityItemQuantityAndWindow(object lateAction, bool hq, uint fish, int number, int delay)
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        bags[0] = new(7, true, 1);
        book.Observe(bags, Now, _ => LogOutputAction.Rod);
        book.BagIncrease(0, 7, true, 1, Now, LogOutputAction.Rod);
        book.Produced(fish, hq, number, Now.AddMilliseconds(delay), action: (LogOutputAction)lateAction, ownsAction: false);
        book.Observe(bags, Now.AddSeconds(5));
        Assert.Null(book.Next(_ => 0));
        Assert.False(book.HasPendingOutputs);
    }

    /// <summary>Two of the run's own in the first slot, next to what the player already had.</summary>
    private static (LogOutputLedger Book, LogBagItem[] Bags) TwoOfTheRunsOwn(uint item, params (int Slot, LogBagItem Item)[] players)
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        foreach (var (slot, has) in players) bags[slot] = has;
        book.Observe(bags, Now);
        bags[0] = new(item, false, 2);
        book.Observe(bags, Now, _ => LogOutputAction.Gather);
        book.BagIncrease(0, item, false, 2, Now, LogOutputAction.Gather);
        book.Produced(item, false, 2, Now, action: LogOutputAction.Gather);
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Equal(1, book.OwnedStacks.Bags);
        return (book, bags);
    }

    [Fact]
    public void ACraftThatEmptiesTheRunsStackDoesntMakeThePlayersRestTheRuns()
    {
        // The player had 5, the run gathered 2, one craft used 5: the 2 left are the player's.
        var (book, bags) = TwoOfTheRunsOwn(7, (1, new(7, false, 5)));
        bags[0] = default;
        bags[1] = new(7, false, 2);
        book.Observe(bags, Now.AddSeconds(4));
        book.BagDebit(0, 7, false, Now.AddSeconds(4));
        book.BagDebit(1, 7, false, Now.AddSeconds(4), left: 2);
        book.Observe(bags, Now.AddSeconds(10));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void WhatACraftTakesFromThePlayersStackIsMadeUpFromTheRuns()
    {
        // The game took the two a craft needed from the player's 999: selling the run's two would leave the player with 997.
        var (book, bags) = TwoOfTheRunsOwn(7, (1, new(7, false, 999)));
        bags[1] = new(7, false, 997);
        book.Observe(bags, Now.AddSeconds(4));
        Assert.Null(book.Next(_ => 0));
        Assert.Equal(0, book.InBags(7, false));
    }

    [Fact]
    public void AStackThePlayerSplitTakesNothingFromTheRuns()
    {
        var (book, bags) = TwoOfTheRunsOwn(7, (1, new(7, false, 5)));
        bags[1] = new(7, false, 3);
        bags[2] = new(7, false, 2);
        book.Observe(bags, Now.AddSeconds(4));
        Assert.Equal(2, book.InBags(7, false));
    }

    [Fact]
    public void AStackThatGrewWhileTheRunsWasUsedUpIsNotTheRuns()
    {
        // The run's two were used up while the player put one of theirs on another: two lie there now, and all of it is theirs.
        var (book, bags) = TwoOfTheRunsOwn(7, (1, new(7, false, 1)), (2, new(7, false, 1)));
        bags[0] = bags[2] = default;
        bags[1] = new(7, false, 2);
        book.Observe(bags, Now.AddSeconds(4));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void ANormalQualityStackHeldForAnotherActivityIsntCoveredByAHighQualityOne()
    {
        var (book, _) = TwoOfTheRunsOwn(7, (1, new(7, true, 5)));
        Assert.Null(book.Next(_ => 2, _ => 0, nqReserve: _ => 2));
        Assert.NotNull(book.Next(_ => 2, _ => 0, nqReserve: _ => 0)); // any quality does: the high-quality ones cover it
        var (spare, _) = TwoOfTheRunsOwn(7, (1, new(7, false, 5)));
        Assert.NotNull(spare.Next(_ => 2, _ => 0, nqReserve: _ => 2));
    }

    [Fact]
    public void AStackWhoseSaleWasNeverConfirmedStaysThePlayersAfterItWasMoved()
    {
        var (book, bags) = TwoOfTheRunsOwn(7);
        var unconfirmed = book.Next(_ => 0)!.Value;
        (bags[0], bags[5]) = (bags[5], bags[0]);
        book.Observe(bags, Now.AddSeconds(4));
        Assert.Equal(1, book.OwnedStacks.Bags); // a sorted stack is still the run's
        book.GiveUp(unconfirmed);
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void AStackWhoseSaleWasNeverConfirmedStaysThePlayersAfterSomeOfItWasUsed()
    {
        var (book, bags) = TwoOfTheRunsOwn(7);
        var unconfirmed = book.Next(_ => 0)!.Value;
        bags[0] = new(7, false, 1);
        book.Observe(bags, Now.AddSeconds(4));
        book.Observe(bags, Now.AddSeconds(8));
        Assert.Equal(1, book.OwnedStacks.Bags);
        book.GiveUp(unconfirmed);
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void TheRunsShareOfAnItemIsKnownWhereverItLies()
    {
        var (book, bags) = TwoOfTheRunsOwn(7, (1, new(7, false, 5)), (2, new(7, true, 3)));
        Assert.Equal((2, 0), (book.InBags(7, false), book.InBags(7, true)));
        bags[0] = new(7, false, 1);
        book.Observe(bags, Now.AddSeconds(4));
        Assert.Equal(1, book.InBags(7, false));
    }

    [Fact]
    public void WhereTheLastCraftedGearLandedIsKnown()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        Assert.False(book.GearGoesToArmoury); // not seen yet

        void Make(int slot, uint item, ulong crafter, DateTimeOffset at)
        {
            bags[slot] = new(item, false, 1, crafter);
            book.Observe(bags, at, _ => LogOutputAction.Craft);
            book.BagIncrease(slot, item, false, 1, at, LogOutputAction.Craft);
            book.Produced(item, false, 1, at, crafter);
            book.Observe(bags, at.AddSeconds(3));
        }

        Make(LogOutputLedger.Index(LogOutputLedger.MainBags, 0), 7, 81, Now.AddMinutes(1));
        Assert.True(book.GearGoesToArmoury);
        Make(0, 8, 0, Now.AddMinutes(2)); // a material says nothing about gear
        Assert.True(book.GearGoesToArmoury);
        Make(1, 9, 81, Now.AddMinutes(3)); // the player changed the game's setting
        Assert.False(book.GearGoesToArmoury);
        Assert.Equal((2, 1), book.OwnedStacks);
    }

    [Fact]
    public void AnIdleGainCannotIncreaseTheQuantityCoveredByTheWorkersEarlierAction()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        bags[0] = new(7, true, 1);
        book.Observe(bags, Now, _ => LogOutputAction.Rod);
        book.BagIncrease(0, 7, true, 1, Now, LogOutputAction.Rod);
        bags[1] = new(7, true, 1);
        book.Observe(bags, Now.AddMilliseconds(90), _ => null);
        book.BagIncrease(1, 7, true, 1, Now.AddMilliseconds(100), workingOn: null);
        book.Produced(7, true, 2, Now.AddMilliseconds(200), action: LogOutputAction.Rod, ownsAction: false);
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void IdlePurchasesAndPreloadingGainsCannotAdoptAManualReceipt()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        Assert.False(book.InventoryReady);
        book.Observe(bags, Now);
        Assert.True(book.InventoryReady);
        bags[0] = new(7, false, 1);
        book.Observe(bags, Now, _ => LogOutputAction.Craft);
        book.BagIncrease(0, 7, false, 1, Now, LogOutputAction.Craft);
        book.MissedObservation();
        Assert.False(book.InventoryReady);
        Assert.False(book.HasPendingOutputs);
        book.Observe(bags, Now.AddMilliseconds(10));
        bags[1] = new(7, false, 1);
        book.Observe(bags, Now.AddMilliseconds(20), _ => null);
        book.BagIncrease(1, 7, false, 1, Now.AddMilliseconds(20), workingOn: null);
        Assert.False(book.HasPendingOutputs);
        book.Produced(7, false, 1, Now.AddMilliseconds(80), action: LogOutputAction.Craft, ownsAction: false);
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Null(book.Next(_ => 0));
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(81, 81, false)]
    [InlineData(47, 81, true)]
    public void CompetingBagGainsWaitForBothSlotsAndTheCorrectCrafter(int transferredCrafter, int expectedCrafter, bool distinct)
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        bags[0] = new(7, false, 1, (ulong)transferredCrafter);
        book.Observe(bags, Now, _ => LogOutputAction.Craft);
        book.BagIncrease(0, 7, false, 1, Now);
        book.Produced(7, false, 1, Now.AddMilliseconds(60), (ulong)expectedCrafter);
        Assert.Null(book.Next(_ => 0));
        Assert.True(book.HasPendingOutputs);
        bags[1] = new(7, false, 1, (ulong)expectedCrafter);
        book.Observe(bags, Now.AddMilliseconds(120));
        book.BagIncrease(1, 7, false, 1, Now.AddMilliseconds(140));
        Assert.Null(book.Next(_ => 0));
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Equal(distinct ? new LogSaleSlot(0, 1, 7, false, 1, (ulong)expectedCrafter) : null, book.Next(_ => 0));
        Assert.False(book.HasPendingOutputs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(81)]
    public void AnExternalInventoryChangeCanDisqualifyEvenAnExactBagGain(int crafter)
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        bags[1] = new(7, false, 1, (ulong)crafter);
        book.Observe(bags, Now, _ => LogOutputAction.Craft);
        book.BagIncrease(1, 7, false, 1, Now);
        book.Produced(7, false, 1, Now.AddMilliseconds(10), (ulong)crafter);
        // The transfer source or real craft destination is the Armoury or another container.
        book.ExternalChange(7, false, Now.AddMilliseconds(80));
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Null(book.Next(_ => 0));
        Assert.False(book.HasPendingOutputs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(47)]
    public void TheLocalCraftCannotClaimUnsignedOrForeignGearWhenItsOutputLandsOutsideTheBags(int transferredCrafter)
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        bags[0] = new(7, false, 1, (ulong)transferredCrafter);
        book.Observe(bags, Now, _ => LogOutputAction.Craft);
        book.BagIncrease(0, 7, false, 1, Now);
        book.Produced(7, false, 1, Now.AddMilliseconds(10), crafter: 81);
        book.Observe(bags, Now.AddSeconds(3));
        Assert.False(book.HasPendingOutputs);
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void ReceiptAndBagChangeWithoutMatchingInventoryEvidenceExpire()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        book.Produced(7, false, 1, Now);
        bags[1] = new(7, false, 1);
        book.Observe(bags, Now.AddMilliseconds(20));
        book.BagIncrease(0, 7, false, 1, Now.AddMilliseconds(40));
        book.Observe(bags, Now.AddSeconds(3));
        Assert.False(book.HasPendingOutputs);
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void ANativeRemovalBetweenBagPollsDropsOnlyTheRemovedStack()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        bags[0] = bags[1] = new(7, false, 1);
        book.Observe(bags, Now, _ => LogOutputAction.Craft);
        book.BagIncrease(0, 7, false, 1, Now);
        book.BagIncrease(1, 7, false, 1, Now);
        book.Produced(7, false, 2, Now);
        book.Observe(bags, Now.AddSeconds(3));
        book.BagDebit(0, 7, false, Now.AddSeconds(4));
        Assert.Equal(new LogSaleSlot(0, 1, 7, false, 1), book.Next(_ => 0));
    }

    [Theory]
    [InlineData(LogOutputAction.Gather)]
    [InlineData(LogOutputAction.Buy)]
    public void WhatACraftLeavesOfTheRunsOwnStackIsStillTheRuns(object kind)
    {
        var book = OwnStack((LogOutputAction)kind, 30, out var bags);
        bags[0] = new(7, false, 27);
        book.Observe(bags, Now.AddSeconds(4));
        book.BagDebit(0, 7, false, Now.AddSeconds(4), left: 27);
        book.Observe(bags, Now.AddSeconds(8));
        Assert.Equal(new LogSaleSlot(0, 0, 7, false, 27), book.Next(_ => 0));
    }

    [Theory]
    [InlineData(27, 0)] // the game reports the stack gone
    [InlineData(27, 26)] // the game reports another count than the one seen
    public void AnUnclearChangeOfTheRunsStackGivesItUp(int seen, int reported)
    {
        var book = OwnStack(LogOutputAction.Gather, 30, out var bags);
        bags[0] = new(7, false, seen);
        book.Observe(bags, Now.AddSeconds(4));
        book.BagDebit(0, 7, false, Now.AddSeconds(4), reported);
        book.Observe(bags, Now.AddSeconds(8));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void WhenTheRunsStackSwapsPlacesWithThePlayersOnlyTheRunsIsSold()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        bags[1] = new(7, false, 6);
        book.Observe(bags, Now);
        bags[0] = new(7, false, 10);
        book.Observe(bags, Now, _ => LogOutputAction.Gather);
        book.BagIncrease(0, 7, false, 10, Now, LogOutputAction.Gather);
        book.Produced(7, false, 10, Now.AddMilliseconds(300), action: LogOutputAction.Gather);
        book.Observe(bags, Now.AddSeconds(3));
        (bags[0], bags[1]) = (bags[1], bags[0]);
        book.Observe(bags, Now.AddSeconds(4));
        book.BagDebit(0, 7, false, Now.AddSeconds(4), left: 6);
        book.BagIncrease(1, 7, false, 4, Now.AddSeconds(4));
        book.Observe(bags, Now.AddSeconds(8));
        Assert.Equal(new LogSaleSlot(0, 1, 7, false, 10), book.Next(_ => 0));
        book.Forget(new(0, 1, 7, false, 10));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void APurchaseThatJoinsThePlayersOwnStackIsNeverSold()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        bags[0] = new(7, false, 5);
        book.Observe(bags, Now);
        bags[0] = new(7, false, 15);
        book.Observe(bags, Now, _ => LogOutputAction.Buy);
        book.BagIncrease(0, 7, false, 10, Now, LogOutputAction.Buy);
        book.Produced(7, false, 10, Now.AddMilliseconds(300), action: LogOutputAction.Buy);
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Null(book.Next(_ => 0));
        // Crafting uses the run's units first: what stays is the player's.
        bags[0] = new(7, false, 5);
        book.Observe(bags, Now.AddSeconds(4));
        book.BagDebit(0, 7, false, Now.AddSeconds(4), left: 5);
        book.Observe(bags, Now.AddSeconds(8));
        Assert.Null(book.Next(_ => 0));
    }

    /// <summary>A ledger that knows one stack in the first slot as the run's.</summary>
    private static LogOutputLedger OwnStack(LogOutputAction action, int amount, out LogBagItem[] bags)
    {
        var book = new LogOutputLedger();
        bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        bags[0] = new(7, false, amount);
        book.Observe(bags, Now, _ => action);
        book.BagIncrease(0, 7, false, amount, Now, action);
        book.Produced(7, false, amount, Now.AddMilliseconds(300), action: action);
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Equal(new LogSaleSlot(0, 0, 7, false, amount), book.Next(_ => 0));
        return book;
    }

    [Fact]
    public void OnlyTheFreshStackOfAConfirmedOutputCanGoToTheShop()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        bags[0] = new(7, false, 5);
        book.Observe(bags, Now);
        bags[0] = new(7, false, 7);
        bags[35] = new(7, false, 3);
        bags[36] = new(42, false, 1);
        book.Produced(7, false, 5, Now);
        book.Observe(bags, Now.AddMilliseconds(150));
        book.BagIncrease(0, 7, false, 2, Now.AddMilliseconds(180));
        book.BagIncrease(35, 7, false, 3, Now.AddMilliseconds(180));
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Equal(new LogSaleSlot(1, 0, 7, false, 3), book.Next(_ => 0));
        book.Forget(new(1, 0, 7, false, 3));
        Assert.Null(book.Next(_ => 0));
    }

    [Theory]
    [InlineData(1053, null, LogOutputAction.Gather, -1)]
    [InlineData(1054, true, LogOutputAction.Gather, 1)]
    [InlineData(1050, true, LogOutputAction.Gather, 1)]
    [InlineData(1158, null, LogOutputAction.Craft, -1)]
    [InlineData(1159, true, LogOutputAction.Craft, 1)]
    [InlineData(1157, true, LogOutputAction.Craft, 1)]
    [InlineData(3512, true, LogOutputAction.Rod, -1)]
    [InlineData(3559, true, LogOutputAction.Rod, 3)]
    [InlineData(3576, null, LogOutputAction.Spear, -1)]
    [InlineData(3577, true, LogOutputAction.Spear, 3)]
    public void OwnSuccessfulActionNamesTheItemAndItsActualYield(uint row, bool? localSource, object action, int parameter)
        => Assert.Equal(((LogOutputAction)action, parameter), LogOutputMessages.Read(row, localSource));

    [Theory]
    [InlineData(1054, false)]
    [InlineData(1050, null)]
    [InlineData(1157, null)]
    [InlineData(1158, false)]
    [InlineData(3559, false)]
    [InlineData(3512, null)]
    [InlineData(3577, false)]
    [InlineData(1057, true)] // full bags
    [InlineData(1160, true)] // failed synthesis
    [InlineData(657, true)] // ordinary item received, including purchases
    public void OtherPlayersFailedActionsAndOrdinaryAcquisitionsNeverGiveSaleCredit(uint row, bool? localSource)
        => Assert.Null(LogOutputMessages.Read(row, localSource));

    [Fact]
    public void SortingAndAReplacedPieceOfGearCannotInheritSaleCredit()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        bags[0] = new(7, true, 1, Crafter: 24);
        book.Observe(bags, Now, _ => LogOutputAction.Craft);
        book.Produced(7, true, 1, Now.AddMilliseconds(100), crafter: 24);
        book.BagIncrease(0, 7, true, 1, Now.AddMilliseconds(110));
        book.Observe(bags, Now.AddSeconds(3));
        Assert.True(book.HasOutputs);
        bags[0] = new(7, true, 1, Crafter: 56);
        book.Observe(bags, Now.AddSeconds(4));
        Assert.Null(book.Next(_ => 0));
        bags[1] = bags[0];
        bags[0] = default;
        book.Observe(bags, Now.AddSeconds(5));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void DebitsExhaustCreditsAndLaterBagContentsNeedTheirOwnAward()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        book.Produced(5, false, 3, Now);
        bags[2] = new(5, false, 3);
        book.Observe(bags, Now);
        book.BagIncrease(2, 5, false, 3, Now);
        book.Observe(bags, Now.AddSeconds(3));
        Assert.True(book.HasOutputs);
        bags[2] = default;
        book.Observe(bags, Now.AddSeconds(4));
        bags[2] = new(5, false, 3);
        book.Observe(bags, Now.AddSeconds(5));
        Assert.Null(book.Next(_ => 0));
        book.Produced(5, false, 3, Now.AddSeconds(9));
        book.Observe(bags, Now.AddSeconds(12));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void SaleRespectsCombinedStockHqReserveAndProtectedIngredients()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        bags[1] = new(41, false, 4);
        book.Observe(bags, Now);
        bags[2] = new(41, true, 2);
        book.Observe(bags, Now, _ => LogOutputAction.Craft);
        book.Produced(41, true, 2, Now);
        book.BagIncrease(2, 41, true, 2, Now);
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Null(book.Next(_ => 5));
        Assert.Null(book.Next(_ => 4, _ => 1));
        Assert.Null(book.Next(_ => 4, saleable: slot => slot.Slot != 1));
        Assert.Equal(new LogSaleSlot(0, 2, 41, true, 2), book.Next(_ => 4));
    }

    [Fact]
    public void ASaleAcknowledgementCannotConsumeAReplacementOrAnotherQuality()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        bags[0] = new(53, true, 1);
        book.Observe(bags, Now, _ => LogOutputAction.Craft);
        book.Produced(53, true, 1, Now);
        book.BagIncrease(0, 53, true, 1, Now);
        book.Observe(bags, Now.AddSeconds(3));
        book.Forget(new(0, 0, 42, true, 1));
        book.Forget(new(0, 0, 53, false, 1));
        Assert.Equal(new LogSaleSlot(0, 0, 53, true, 1), book.Next(_ => 0));
        book.Clear();
        Assert.False(book.HasOutputs);
    }

    [Fact]
    public void ALateAwardDuringABagSortCannotAuthorizeTheNextUnrelatedDeposit()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        bags[0] = new(32, false, 1);
        book.Observe(bags, Now);
        bags[1] = bags[0];
        bags[0] = default;
        book.Observe(bags, Now.AddMilliseconds(10));
        book.Produced(32, false, 1, Now.AddMilliseconds(100));
        bags[2] = new(32, false, 1);
        book.Observe(bags, Now.AddMilliseconds(200));
        book.BagIncrease(2, 32, false, 1, Now.AddMilliseconds(250));
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void TheFirstPersonAndPublicPresentationOfOneAwardCanOnlyCreditItOnce()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        book.Produced(32, false, 1, Now);
        bags[0] = new(32, false, 1);
        book.Observe(bags, Now.AddMilliseconds(10));
        book.BagIncrease(0, 32, false, 1, Now.AddMilliseconds(10));
        book.Produced(32, false, 1, Now.AddMilliseconds(20));
        bags[1] = new(32, false, 1);
        book.Observe(bags, Now.AddMilliseconds(30));
        book.BagIncrease(1, 32, false, 1, Now.AddMilliseconds(30));
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void ItemsAddedOutsideTheOwnedActionCannotBePairedWithALaterResult()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        bags[0] = new(39, false, 1);
        book.Observe(bags, Now.AddMilliseconds(10), workingOn: _ => null);
        book.BagIncrease(0, 39, false, 1, Now.AddMilliseconds(10), workingOn: null);
        book.Produced(39, false, 1, Now.AddMilliseconds(50));
        Assert.Null(book.Next(_ => 0));
        // The actual award can arrive after the node closed.
        bags[1] = new(39, false, 1);
        book.Observe(bags, Now.AddMilliseconds(100), workingOn: _ => null);
        book.BagIncrease(1, 39, false, 1, Now.AddMilliseconds(110), workingOn: null);
        book.Observe(bags, Now.AddSeconds(3));
        Assert.Equal(new LogSaleSlot(0, 1, 39, false, 1), book.Next(_ => 0));
    }

    [Fact]
    public void LoadingAnAreaKeepsUnchangedOwnedStacksAndDropsUnsettledAwardsAndChangedSlots()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        bags[0] = new(7, false, 1);
        bags[1] = new(8, false, 2);
        book.Observe(bags, Now, _ => LogOutputAction.Craft);
        book.Produced(7, false, 1, Now);
        book.Produced(8, false, 2, Now);
        book.BagIncrease(0, 7, false, 1, Now);
        book.BagIncrease(1, 8, false, 2, Now);
        book.Observe(bags, Now.AddSeconds(3));
        var loading = Now.AddSeconds(4);
        book.Produced(9, false, 1, loading);
        book.MissedObservation();
        Assert.False(book.HasOutputs);
        book.Produced(10, false, 1, loading.AddMilliseconds(10));
        bags[1] = new(8, false, 1);
        bags[2] = new(9, false, 1);
        book.Observe(bags, loading.AddMilliseconds(200));
        book.BagIncrease(2, 9, false, 1, loading.AddMilliseconds(250));
        book.Produced(9, false, 1, loading.AddMilliseconds(500));
        bags[3] = new(10, false, 1);
        book.Observe(bags, loading.AddMilliseconds(600));
        book.BagIncrease(3, 10, false, 1, loading.AddMilliseconds(650));
        book.Observe(bags, loading.AddSeconds(3));
        Assert.Equal(new LogSaleSlot(0, 0, 7, false, 1), book.Next(_ => 0));
        book.Forget(new(0, 0, 7, false, 1));
        Assert.Null(book.Next(_ => 0));
    }

    /// <summary>A ledger with one crafted piece in the given slots, all awarded and settled.</summary>
    private static (LogOutputLedger Book, LogBagItem[] Bags) Crafted(params int[] slots)
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        book.Observe(bags, Now);
        foreach (var slot in slots) bags[slot] = new(7, false, 1, Crafter: 81);
        book.Observe(bags, Now, _ => LogOutputAction.Craft);
        foreach (var slot in slots) book.BagIncrease(slot, 7, false, 1, Now, LogOutputAction.Craft);
        book.Produced(7, false, slots.Length, Now, crafter: 81);
        book.Observe(bags, Now.AddSeconds(3));
        return (book, bags);
    }

    [Fact]
    public void GearTheGamePutStraightIntoTheArmouryChestIsSoldToo()
    {
        // The game's own setting, on by default: new gear goes to the Armoury Chest, not the bags.
        var (book, _) = Crafted(LogOutputLedger.Index(bag: 5, slot: 49));
        Assert.True(book.HasOutputs);
        Assert.Equal(new LogSaleSlot(5, 49, 7, false, 1, 81), book.Next(_ => 0));
        book.Forget(new(5, 49, 7, false, 1, 81));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void ANeededPieceIsKeptAndACopyInTheArmouryChestIsNoReplacementForIt()
    {
        var chest = LogOutputLedger.Index(bag: 5, slot: 0);
        Assert.Null(Crafted(chest).Book.Next(_ => 1));
        // The one in the bags is the one that can be used: only the other goes.
        var (book, _) = Crafted(3, chest);
        Assert.Equal(new LogSaleSlot(5, 0, 7, false, 1, 81), book.Next(_ => 1));
        book.Forget(new(5, 0, 7, false, 1, 81));
        Assert.Null(book.Next(_ => 1));
    }

    [Theory]
    [InlineData(0, 34, 34)]
    [InlineData(3, 34, 139)]
    [InlineData(4, 0, 140)]
    [InlineData(4, 49, 189)]
    [InlineData(0, 35, -1)]
    [InlineData(4, 50, -1)]
    [InlineData(-1, 0, -1)]
    [InlineData(15, 0, -1)]
    public void EveryBagSlotHasItsOwnPlaceInTheLedger(int bag, int slot, int index)
        => Assert.Equal(index, LogOutputLedger.Index(bag, slot));

    [Fact]
    public void WhatTheRunMadeIsStillKnownWhenTheBagsAreSorted()
    {
        var (book, bags) = Crafted(0, 1);
        bags[0] = new(9, false, 3);
        bags[1] = default;
        bags[20] = bags[LogOutputLedger.Index(4, 2)] = new(7, false, 1, Crafter: 81);
        book.Observe(bags, Now.AddMinutes(5));
        Assert.Equal(new LogSaleSlot(0, 20, 7, false, 1, 81), book.Next(_ => 0));
        book.Forget(new(0, 20, 7, false, 1, 81));
        Assert.Equal(new LogSaleSlot(4, 2, 7, false, 1, 81), book.Next(_ => 0));
        book.Forget(new(4, 2, 7, false, 1, 81));
        Assert.Null(book.Next(_ => 0));
    }

    [Theory]
    [InlineData(0)]  // back into the very slot the run's stack was in
    [InlineData(20)]
    public void AnEqualStackThatComesInAfterTheRunsOwnLeftIsThePlayers(int slot)
    {
        var (book, bags) = Crafted(0);
        bags[0] = default; // sold, used up or given to a retainer while the run was paused or stopped
        book.Observe(bags, Now.AddMinutes(1));
        Assert.False(book.Remembers);
        bags[slot] = new(7, false, 1, Crafter: 81); // an older one of the player's, out of a retainer
        book.Observe(bags, Now.AddMinutes(2));
        book.Observe(bags, Now.AddMinutes(3));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void WhenThePlayersEqualStackMovesWithTheRunsNeitherIsSold()
    {
        var (book, bags) = Crafted(0);
        bags[5] = new(7, false, 1, Crafter: 81); // the player's own
        book.Observe(bags, Now.AddMinutes(1));
        (bags[0], bags[5]) = (default, default);
        bags[10] = bags[11] = new(7, false, 1, Crafter: 81);
        book.Observe(bags, Now.AddMinutes(2));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void AStackThatChangedWhileNothingWasWatchedIsGivenUp()
    {
        var (book, bags) = Crafted(0, 1);
        book.MissedObservation();
        Assert.True(book.Remembers);
        bags[0] = default;
        bags[20] = new(7, false, 1, Crafter: 81);
        book.Observe(bags, Now.AddMinutes(5));
        Assert.Equal(new LogSaleSlot(0, 1, 7, false, 1, 81), book.Next(_ => 0));
        book.Forget(new(0, 1, 7, false, 1, 81));
        Assert.Null(book.Next(_ => 0));
    }
}
