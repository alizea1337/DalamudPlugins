using System;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LogbookOutputTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [Fact]
    public void OnlyTheFreshStackOfAConfirmedOutputCanGoToTheShop()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[140];
        bags[0] = new(7, false, 5);
        book.Observe(bags, Now);
        bags[0] = new(7, false, 7);
        bags[35] = new(7, false, 3);
        bags[36] = new(42, false, 1);
        book.Produced(7, false, 5, Now);
        book.Observe(bags, Now.AddMilliseconds(150));
        Assert.Equal(new LogSaleSlot(1, 0, 7, false, 3), book.Next(_ => 0));
        book.Sold(new(1, 0, 7, false, 3));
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
        var bags = new LogBagItem[140];
        book.Observe(bags, Now);
        bags[0] = new(7, true, 1, Crafter: 24);
        book.Observe(bags, Now);
        book.Produced(7, true, 1, Now.AddMilliseconds(100));
        Assert.True(book.HasOutputs);
        bags[0] = new(7, true, 1, Crafter: 56);
        book.Observe(bags, Now.AddSeconds(1));
        Assert.Null(book.Next(_ => 0));
        bags[1] = bags[0];
        bags[0] = default;
        book.Observe(bags, Now.AddSeconds(2));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void DebitsExhaustCreditsAndLaterBagContentsNeedTheirOwnAward()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[140];
        book.Observe(bags, Now);
        book.Produced(5, false, 3, Now);
        bags[2] = new(5, false, 3);
        book.Observe(bags, Now);
        bags[2] = default;
        book.Observe(bags, Now.AddSeconds(1));
        bags[2] = new(5, false, 3);
        book.Observe(bags, Now.AddSeconds(2));
        Assert.Null(book.Next(_ => 0));
        book.Produced(5, false, 3, Now.AddSeconds(6));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void SaleRespectsCombinedStockHqReserveAndProtectedIngredients()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[140];
        bags[1] = new(41, false, 4);
        book.Observe(bags, Now);
        bags[2] = new(41, true, 2);
        book.Observe(bags, Now);
        book.Produced(41, true, 2, Now);
        Assert.Null(book.Next(_ => 5));
        Assert.Null(book.Next(_ => 4, _ => 1));
        Assert.Null(book.Next(_ => 4, saleable: slot => slot.Slot != 1));
        Assert.Equal(new LogSaleSlot(0, 2, 41, true, 2), book.Next(_ => 4));
    }

    [Fact]
    public void ASaleAcknowledgementCannotConsumeAReplacementOrAnotherQuality()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[140];
        book.Observe(bags, Now);
        bags[0] = new(53, true, 1);
        book.Observe(bags, Now);
        book.Produced(53, true, 1, Now);
        book.Sold(new(0, 0, 42, true, 1));
        book.Sold(new(0, 0, 53, false, 1));
        Assert.Equal(new LogSaleSlot(0, 0, 53, true, 1), book.Next(_ => 0));
        book.Clear();
        Assert.False(book.HasOutputs);
    }

    [Fact]
    public void ALateAwardDuringABagSortCannotAuthorizeTheNextUnrelatedDeposit()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[140];
        bags[0] = new(32, false, 1);
        book.Observe(bags, Now);
        bags[1] = bags[0];
        bags[0] = default;
        book.Observe(bags, Now.AddMilliseconds(10));
        book.Produced(32, false, 1, Now.AddMilliseconds(100));
        bags[2] = new(32, false, 1);
        book.Observe(bags, Now.AddMilliseconds(200));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void TheFirstPersonAndPublicPresentationOfOneAwardCanOnlyCreditItOnce()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[140];
        book.Observe(bags, Now);
        book.Produced(32, false, 1, Now);
        bags[0] = new(32, false, 1);
        book.Observe(bags, Now.AddMilliseconds(10));
        book.Produced(32, false, 1, Now.AddMilliseconds(20));
        bags[1] = new(32, false, 1);
        book.Observe(bags, Now.AddMilliseconds(30));
        book.Sold(new(0, 0, 32, false, 1));
        Assert.Null(book.Next(_ => 0));
    }

    [Fact]
    public void ItemsAddedOutsideTheOwnedActionCannotBePairedWithALaterResult()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[140];
        book.Observe(bags, Now);
        bags[0] = new(39, false, 1);
        book.Observe(bags, Now.AddMilliseconds(10), workingOn: _ => false);
        book.Produced(39, false, 1, Now.AddMilliseconds(50));
        Assert.Null(book.Next(_ => 0));
        // The actual award can arrive after the node closed.
        bags[1] = new(39, false, 1);
        book.Observe(bags, Now.AddMilliseconds(100), workingOn: _ => false);
        Assert.Equal(new LogSaleSlot(0, 1, 39, false, 1), book.Next(_ => 0));
    }

    [Fact]
    public void LoadingAnAreaKeepsUnchangedOwnedStacksAndDropsUnsettledAwardsAndChangedSlots()
    {
        var book = new LogOutputLedger();
        var bags = new LogBagItem[140];
        book.Observe(bags, Now);
        bags[0] = new(7, false, 1);
        bags[1] = new(8, false, 2);
        book.Observe(bags, Now);
        book.Produced(7, false, 1, Now);
        book.Produced(8, false, 2, Now);
        book.Produced(9, false, 1, Now);
        book.MissedObservation();
        Assert.False(book.HasOutputs);
        book.Produced(10, false, 1, Now.AddMilliseconds(10));
        bags[1] = new(8, false, 1);
        bags[2] = new(9, false, 1);
        book.Observe(bags, Now.AddMilliseconds(200));
        book.Produced(9, false, 1, Now.AddMilliseconds(500));
        bags[3] = new(10, false, 1);
        book.Observe(bags, Now.AddMilliseconds(600));
        Assert.Equal(new LogSaleSlot(0, 0, 7, false, 1), book.Next(_ => 0));
        book.Sold(new(0, 0, 7, false, 1));
        Assert.Null(book.Next(_ => 0));
    }
}
