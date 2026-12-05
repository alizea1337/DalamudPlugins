using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Modules.Logbook.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public class LogbookSaleIntegrationTests
{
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

    private sealed class Counter : ILogSaleCounter
    {
        public LogSalePrompt? Prompt { get; set; } = new(7, "Sell this stack?", false);
        public List<bool> Answers { get; } = [];
        public bool? Eligible { get; init; }
        public bool? MaySell() => Eligible;
        public bool Reply(LogSalePrompt prompt, bool accept) { Answers.Add(accept); return true; }
        public bool Confirmed(LogSaleReceipt receipt) => receipt.Confirmed(5, 100, false);
        public bool Declined(LogSaleReceipt receipt, bool dismissed) => receipt.Declined(dismissed, Prompt == null, 5, true);
    }
}
