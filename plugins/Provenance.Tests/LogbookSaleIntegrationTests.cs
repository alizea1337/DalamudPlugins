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
}
