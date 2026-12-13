using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Orders.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public sealed class RecoveryTests
{
    [Theory]
    [InlineData(4, 11, 4)]
    [InlineData(17, 18, 4)]
    [InlineData(4, 6, 9)]
    [InlineData(17, 22, 0)]
    public void Replanning_a_mixed_target_counts_only_gains_beyond_the_restock_share(int before, int now, int left)
    {
        var order = new Order();
        order.Add(Bow, 5, hq: false);
        order.Add(Bow, 10, hq: false, mode: OrderMode.RestockTo);
        var options = new PlannerOptions { TargetGained = (_, _) => now - before };
        var owned = new Dictionary<uint, int> { [Bow] = now };
        Assert.Equal(left, Planner.Build(order, new FakeCatalog(), owned, options)[Bow]!.Crafts);
    }
}
