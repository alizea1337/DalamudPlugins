using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Orders;
using Provenance.Modules.Logbook.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public class LogbookSaleIntegrationTests
{
    [Theory]
    [InlineData(LinkEventState.None, true, false, true)]
    [InlineData(LinkEventState.Taking, true, false, false)]
    [InlineData(LinkEventState.Taking, false, true, true)]
    [InlineData(LinkEventState.LeftForPlayer, true, false, true)]
    [InlineData(LinkEventState.None, false, false, false)]
    public void OnlyTheActiveTransportMayHandleItsOwnMenuOnTheWalkToAShop(
        LinkEventState transport, bool menu, bool other, bool stop)
        => Assert.Equal(stop, LogSaleStart.UnexpectedWindow(transport, menu, other));

    [Fact]
    public void ATicketOnlyGoesToItsOwnTeleport()
    {
        Assert.False(LogSaleStart.UnexpectedWindow(LinkEventState.None, menu: false, other: false, question: true, ticket: true));
        Assert.True(LogSaleStart.UnexpectedWindow(LinkEventState.None, menu: false, other: true, question: true, ticket: true));
    }

    // Every lift in the shipped link table (Kugane's airship-landing lifts included) asks its Warp question. Navigation answers
    // only that question and hands any other window to the player, so the walk stops once the event is no longer Taking.
    [Theory]
    [InlineData(LinkEventState.Taking, false)]
    [InlineData(LinkEventState.None, true)]
    [InlineData(LinkEventState.LeftForPlayer, true)]
    public void OnlyTheActiveTransportMayHandleItsOwnQuestionOnTheWalkToAShop(LinkEventState transport, bool stop)
    {
        Assert.Equal(stop, LogSaleStart.UnexpectedWindow(transport, menu: false, other: false, question: true));
        Assert.True(LogSaleStart.UnexpectedWindow(transport, menu: false, other: true, question: true));
    }

    [Fact]
    public void OreSelectedForSaleIsKeptWhenANewOrderNeedsItThroughAnIngot()
    {
        var catalog = new FakeCatalog();
        var ingot = catalog.RecipesFor(Ingot).Single();
        var pages = new LogRecipeNeeds([new LogEntry(ingot.RecipeId, Ingot, 9, 1, "Copper Ingot")]);
        var order = new Order();
        var ledger = new LogOutputLedger();
        var bags = new LogBagItem[LogOutputLedger.Slots];
        var time = DateTimeOffset.UnixEpoch;
        bags[0] = new(Ore, false, 1);
        ledger.Observe(bags, time);
        bags[1] = new(Ore, false, 2);
        ledger.Produced(Ore, false, 2, time);
        ledger.BagIncrease(1, Ore, false, 2, time);
        ledger.Observe(bags, time);
        ledger.Observe(bags, time.AddSeconds(3));
        var stock = new Dictionary<uint, int> { [Ore] = 3 };

        LogSaleSlot? Next()
        {
            var materials = CraftMaterialBudget.Build(catalog, pages, order, stock, new(), new())!;
            return ledger.Next(materials.Needed);
        }

        pages.Scan(catalog.Recipe, _ => false, 1);
        Assert.Null(Next()); // The outstanding ingot needs two of the three ore.
        pages.Scan(catalog.Recipe, _ => true, 1);
        Assert.Equal(new LogSaleSlot(0, 1, Ore, false, 2), Next());
        order.Add(Rivets, 1, hq: false); // The player adds rivets while the merchant is open.
        Assert.Null(Next());
        order.Lines.Clear();
        Assert.Equal(new LogSaleSlot(0, 1, Ore, false, 2), Next());
    }

    [Fact]
    public void Unreadable_stock_defers_both_initial_selection_and_the_open_sale_prompt()
    {
        var stack = new LogSaleSlot(0, 1, 5, false, 2);
        var unreadable = LogSaleSelection.Read(false, () => throw new System.Exception());
        Assert.False(unreadable.Readable);
        Assert.Null(unreadable.MaySell(stack));
        var none = LogSaleSelection.Read(true, () => null);
        Assert.True(none.Readable);
        Assert.False(none.MaySell(stack));
        var found = LogSaleSelection.Read(true, () => stack);
        Assert.True(found.MaySell(stack));
        Assert.False(found.MaySell(stack with { Quantity = 1 }));
    }

    [Fact]
    public void Initial_stock_check_waits_then_finishes_without_visiting_a_merchant()
    {
        var check = new LogSaleStart();
        var now = DateTimeOffset.UnixEpoch;
        var visits = new List<LogSaleSlot>();
        check.Begin(now);
        check.Tick(now, () => default, visits.Add);
        Assert.False(check.Finished);
        check.Tick(now.AddSeconds(1), () => new(true, null), visits.Add);
        Assert.True(check.Finished);
        Assert.Null(check.Failure);
        Assert.Empty(visits);
    }

    [Fact]
    public void AMenuThatNeverAppearedCanBeRequestedOnceMoreBeforeSell()
    {
        var now = DateTime.UnixEpoch;
        var menu = new LogSaleMenu();
        menu.Requested(now);
        var sends = 0;
        bool Open() { sends++; return true; }
        Assert.False(menu.RetryMissing(now.AddMilliseconds(200), idle: true, Open));
        Assert.False(menu.RetryMissing(now.AddSeconds(2), idle: false, Open));
        Assert.False(menu.RetryMissing(now.AddSeconds(3), idle: true, Open)); // short gap in shop updates
        Assert.False(menu.RetryMissing(now.AddMilliseconds(3100), idle: false, Open));
        Assert.False(menu.RetryMissing(now.AddSeconds(4), idle: true, Open));
        Assert.False(menu.RetryMissing(now.AddMilliseconds(4500), idle: true, () => false)); // stock unreadable
        Assert.True(menu.RetryMissing(now.AddSeconds(5), idle: true, Open));
        Assert.False(menu.RetryMissing(now.AddSeconds(7), idle: true, Open));
        Assert.Equal(1, sends);

        var closing = new LogSaleMenu();
        closing.Requested(now);
        closing.Seen(); // visible during a busy frame, gone by the next check
        Assert.False(closing.RetryMissing(now.AddSeconds(3), idle: true, Open));
        Assert.Equal(1, sends);
    }

    [Fact]
    public void TheSellEntryNeedsBothRowDataAndTheFullListBeforeItCanBeSelected()
    {
        Assert.False(LogSaleMenu.HasRows(0, 8, 0));
        Assert.False(LogSaleMenu.HasRows(3, 10, 3));
        Assert.False(LogSaleMenu.HasRows(3, 11, 1));
        Assert.False(LogSaleMenu.HasRows(33, 41, 33));
        Assert.True(LogSaleMenu.HasRows(3, 11, 3));
    }

    [Fact]
    public void ThreeStacksCanSellWhenTheSecondPaymentPrecedesTheShopAndMenuRefresh()
    {
        var now = DateTime.UnixEpoch;
        var shop = new Counter { Eligible = true };
        for (var stack = 1; stack <= 3; stack++)
        {
            var menu = new LogSaleMenu();
            if (stack == 3)
            {
                // A short idle gap before the merchant renews the buyback list and closes the last prompt.
                Assert.False(menu.Ready(now, idle: true, dialogue: false));
                Assert.False(menu.Ready(now.AddMilliseconds(200), idle: false, dialogue: true));
                Assert.False(menu.Ready(now.AddSeconds(1), idle: true, dialogue: true));
                now = now.AddSeconds(2);
            }
            Assert.False(menu.Ready(now, idle: true, dialogue: false));
            Assert.True(menu.Ready(now.AddMilliseconds(500), idle: true, dialogue: false));
            menu.Requested(now.AddMilliseconds(500));
            if (stack == 3)
            {
                Assert.False(menu.RetryMissing(now.AddSeconds(1), true, () => true));
                Assert.True(menu.RetryMissing(now.AddSeconds(3), true, () => true));
                now = now.AddSeconds(3);
            }
            menu.Seen();
            Assert.False(menu.RetryMissing(now.AddSeconds(4), true, () => true));
            shop.Prompt = new(7, "Sell this stack?", false);
            shop.Paid = false;
            var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));
            Assert.Equal(LogSaleProgress.Wait, sale.Tick(now.AddSeconds(1), shop));
            shop.Paid = true;
            Assert.Equal(LogSaleProgress.Sold, sale.Tick(now.AddSeconds(2), shop));
            Assert.Equal(stack, shop.Answers.Count);
            now = now.AddSeconds(2);
        }
        Assert.All(shop.Answers, answer => Assert.True(answer));
    }

    [Fact]
    public void RepeatedQuantityWithAProtectionWarningVetoesTheFollowingQuestion()
    {
        var now = DateTime.UnixEpoch;
        var shop = new Counter { Eligible = true, Prompt = new(4, null, false) };
        var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));
        sale.Tick(now, shop);
        shop.Prompt = new(4, null, true);
        sale.Tick(now.AddSeconds(1), shop);
        shop.Prompt = new(7, "Sell this stack?", false);
        sale.Tick(now.AddSeconds(2), shop);
        Assert.True(sale.ProtectedStack);
        Assert.Equal(new[] { true, false }, shop.Answers);
    }

    [Fact]
    public void AQuestionWithNewWrappingIsStillTheSameQuestion()
    {
        var now = DateTime.UnixEpoch;
        var shop = new Counter { Eligible = true };
        var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));
        sale.Tick(now, shop);
        shop.Prompt = new(9, "Sell\nTHIS sta\u00ADck?", false);
        sale.Tick(now.AddSeconds(1), shop);
        sale.Cancel(shop);
        Assert.Equal(new[] { true }, shop.Answers);
    }

    [Fact]
    public void ConfirmedQuantityIsNeverResentWhenItReappearsAfterAnotherPrompt()
    {
        var now = DateTime.UnixEpoch;
        var quantity = new LogSalePrompt(4, null, false);
        var shop = new Counter { Eligible = true, Prompt = quantity };
        var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));

        sale.Tick(now, shop);
        shop.Prompt = new(7, "Sell this stack?", false);
        sale.Tick(now.AddSeconds(1), shop);
        shop.Prompt = quantity;
        sale.Tick(now.AddSeconds(2), shop);
        sale.Cancel(shop);

        Assert.Equal(new[] { true, true }, shop.Answers);
        Assert.True(sale.Pending);
    }

    [Fact]
    public void TheFirstFrameShowingPaymentCanAlsoBeTheDeadline()
    {
        var now = DateTime.UnixEpoch;
        var shop = new Counter { Eligible = true };
        var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));
        Assert.Equal(LogSaleProgress.Wait, sale.Tick(now, shop));
        shop.Prompt = null;
        shop.Paid = true;

        Assert.Equal(LogSaleProgress.Sold, sale.Tick(now.AddSeconds(12), shop));
        Assert.False(sale.Pending);
        Assert.Equal(new[] { true }, shop.Answers);
    }

    [Fact]
    public void AReadThatFailsRightAfterTheSellClickWaitsForThePaymentInsteadOfGivingUp()
    {
        var now = DateTime.UnixEpoch;
        var shop = new Counter { Prompt = null, Broken = true };
        var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));
        Assert.Equal(LogSaleProgress.Wait, sale.Tick(now, shop));
        Assert.NotNull(sale.Trouble);
        Assert.True(sale.Pending);

        shop.Broken = false;
        shop.Paid = true;
        Assert.Equal(LogSaleProgress.Sold, sale.Tick(now.AddSeconds(1), shop));
        Assert.Empty(shop.Answers);
    }

    [Fact]
    public void AReadThatStillFailsAtTheDeadlineIsReportedAndTheSaleKeptForReview()
    {
        var now = DateTime.UnixEpoch;
        var shop = new Counter { Prompt = null, Broken = true };
        var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));
        sale.Tick(now, shop);
        Assert.Throws<InvalidOperationException>(() => sale.Tick(now.AddSeconds(12), shop));
        Assert.True(sale.Pending);
    }

    [Fact]
    public void AnAnswerThatFailedOnItsWayOutIsNeverSentAgain()
    {
        var now = DateTime.UnixEpoch;
        var shop = new Counter { Eligible = true, BreakAfterReply = true };
        var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));
        for (var s = 0; s < 5; s++) Assert.Equal(LogSaleProgress.Wait, sale.Tick(now.AddSeconds(s), shop));
        Assert.Equal(new[] { true }, shop.Answers);
    }

    [Fact]
    public void ADeclineThatFailedOnItsWayOutStillCountsAsKeptOnceTheQuestionIsGone()
    {
        var now = DateTime.UnixEpoch;
        var shop = new Counter { Eligible = false, BreakAfterReply = true };
        var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));
        Assert.Equal(LogSaleProgress.Wait, sale.Tick(now, shop));
        shop.Prompt = null;
        Assert.Equal(LogSaleProgress.Kept, sale.Tick(now.AddSeconds(1), shop));
        Assert.Equal(new[] { false }, shop.Answers);
    }

    [Fact]
    public void AShopGoneForAMomentBetweenSalesIsWaitedForButNotForLong()
    {
        var now = DateTime.UnixEpoch;
        var menu = new LogSaleMenu();
        Assert.False(menu.ShopLost(now, there: false));
        Assert.False(menu.ShopLost(now.AddSeconds(1.5), there: false));
        Assert.False(menu.ShopLost(now.AddSeconds(1.6), there: true));
        Assert.False(menu.ShopLost(now.AddSeconds(2.5), there: false)); // a new gap has its own time
        Assert.True(menu.ShopLost(now.AddSeconds(4.5), there: false));
    }

    [Fact]
    public void The_shop_still_takes_stacks_once_it_shows_its_buyback_list()
    {
        // The modes as FFXIVClientStructs names them: 0 none, 1 normal, 2 buyback. That a shop changes to 2 after a sale is assumed, not seen.
        Assert.True(LogSaleShop.TakesStacks(mode: 1, retainer: false));
        Assert.True(LogSaleShop.TakesStacks(mode: 2, retainer: false));
        Assert.False(LogSaleShop.TakesStacks(mode: 0, retainer: false));
        Assert.False(LogSaleShop.TakesStacks(mode: 3, retainer: false));
        Assert.False(LogSaleShop.TakesStacks(mode: 1, retainer: true));
    }

    [Fact]
    public void A_lost_shop_is_opened_again_and_only_a_visit_that_sold_nothing_holds_the_run()
    {
        Assert.Equal(LogSaleLoss.Reopen, LogSaleShop.Lost(sold: 1, soldHere: 1, inVain: 0, dialogue: false, anotherShop: false));
        Assert.Equal(LogSaleLoss.Reopen, LogSaleShop.Lost(sold: 0, soldHere: 0, inVain: 0, dialogue: false, anotherShop: false));
        // Opened again and lost again without a sale: once is enough, or it would be opened for ever.
        Assert.Equal(LogSaleLoss.Hold, LogSaleShop.Lost(sold: 0, soldHere: 0, inVain: 1, dialogue: false, anotherShop: false));
        Assert.Equal(LogSaleLoss.EndVisit, LogSaleShop.Lost(sold: 3, soldHere: 0, inVain: 1, dialogue: false, anotherShop: false));
        // Something the player opened is the player's to close.
        Assert.Equal(LogSaleLoss.Hold, LogSaleShop.Lost(sold: 1, soldHere: 1, inVain: 0, dialogue: true, anotherShop: false));
        Assert.Equal(LogSaleLoss.Hold, LogSaleShop.Lost(sold: 1, soldHere: 1, inVain: 0, dialogue: false, anotherShop: true));
    }

    [Fact]
    public void A_shop_closed_to_be_opened_again_is_left_the_way_the_merchant_ends_the_talk()
    {
        // Nothing is decided while the shop closes, or while the game still holds the character: the merchant's menu may be on its way.
        Assert.Equal(LogSaleReturn.Wait, LogSaleShop.Return(shop: true, talk: false, menu: false, held: true));
        Assert.Equal(LogSaleReturn.Wait, LogSaleShop.Return(shop: false, talk: false, menu: false, held: true));
        // A closing line is clicked on, and what follows it looked at again: it may be the end of the talk.
        Assert.Equal(LogSaleReturn.Line, LogSaleShop.Return(shop: false, talk: true, menu: false, held: true));
        Assert.Equal(LogSaleReturn.Menu, LogSaleShop.Return(shop: false, talk: false, menu: true, held: true));
        Assert.Equal(LogSaleReturn.Merchant, LogSaleShop.Return(shop: false, talk: false, menu: false, held: false));
    }

    [Fact]
    public void Unreadable_open_sale_prompt_is_declined_at_the_deadline_and_review_clears_the_receipt()
    {
        var now = DateTime.UnixEpoch;
        var shop = new Counter();
        var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));
        Assert.Equal(LogSaleProgress.Wait, sale.Tick(now, shop));
        Assert.Equal(LogSaleProgress.Wait, sale.Tick(now.AddSeconds(11), shop));
        Assert.Empty(shop.Answers);
        Assert.Equal(LogSaleProgress.TimedOut, sale.Tick(now.AddSeconds(12), shop));
        Assert.Equal(new[] { false }, shop.Answers);
        Assert.True(sale.Pending);
        Assert.False(sale.ReviewReceipt(shop)); // The game still shows the dialogue.
        shop.Prompt = null;
        Assert.True(sale.ReviewReceipt(shop));
        Assert.False(sale.Pending);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Timeout_keeps_an_unverifiable_sale_for_review(bool alreadyAccepted)
    {
        var now = DateTime.UnixEpoch;
        var shop = new Counter { Eligible = alreadyAccepted ? true : null };
        var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));
        sale.Tick(now, shop);
        if (!alreadyAccepted) shop.Prompt = null; // No recognised prompt to decline at the deadline.
        Assert.Equal(LogSaleProgress.TimedOut, sale.Tick(now.AddSeconds(12), shop));
        shop.Prompt = null;
        Assert.False(sale.ReviewReceipt(shop));
        Assert.True(sale.Pending);
        Assert.DoesNotContain(false, shop.Answers);
        Assert.Equal(alreadyAccepted ? 1 : 0, shop.Answers.Count);
    }

    [Fact]
    public void ARefusedSendAfterAnAcceptedQuantityIsNotTakenAsTheStackBeingKept()
    {
        var now = DateTime.UnixEpoch;
        var shop = new Counter { Eligible = true, Prompt = new(4, null, false) };
        var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));
        sale.Tick(now, shop);
        shop.Prompt = new(7, "Sell this stack?", false);
        shop.Refuse = true;
        sale.Tick(now.AddSeconds(1), shop);
        shop.Prompt = null;
        Assert.Equal(LogSaleProgress.TimedOut, sale.Tick(now.AddSeconds(12), shop));

        Assert.False(sale.ReviewReceipt(shop));
        Assert.True(sale.Pending);
    }

    [Fact]
    public void ARefusedDeclineAfterAnAcceptedQuantityIsNotTakenAsTheStackBeingKept()
    {
        var now = DateTime.UnixEpoch;
        var shop = new Counter { Eligible = true, Prompt = new(4, null, false) };
        var sale = new LogSaleTransaction(new(5, 2, 100), now.AddSeconds(12));
        sale.Tick(now, shop);
        shop.Prompt = new(7, "Sell this stack?", false);
        shop.Eligible = false;
        shop.Refuse = true;
        sale.Tick(now.AddSeconds(1), shop);
        shop.Prompt = null;
        Assert.Equal(LogSaleProgress.TimedOut, sale.Tick(now.AddSeconds(12), shop));

        Assert.False(sale.ReviewReceipt(shop));
        Assert.True(sale.Pending);
    }

    private sealed class Counter : ILogSaleCounter
    {
        public LogSalePrompt? Prompt { get; set; } = new(7, "Sell this stack?", false);
        public List<bool> Answers { get; } = [];
        public bool? Eligible { get; set; }
        public bool? MaySell() => Eligible;
        public bool Refuse { get; set; }
        public bool Reply(LogSalePrompt prompt, bool accept) { if (Refuse) return false; Answers.Add(accept); if (BreakAfterReply) throw new InvalidOperationException(); return true; }
        public bool BreakAfterReply { get; set; }
        public bool Broken { get; set; }
        public bool Paid { get; set; }
        public bool Confirmed(LogSaleReceipt receipt) => Broken ? throw new InvalidOperationException() : Paid ? receipt.Confirmed(3, 104, true) : receipt.Confirmed(5, 100, false);
        public bool Declined(LogSaleReceipt receipt, bool dismissed) => receipt.Declined(dismissed, Prompt == null, 5, true);
    }
}
