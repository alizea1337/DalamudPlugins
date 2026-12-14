using System;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Scrips;
using Provenance.Modules.Orders.Logic;
using Xunit;

namespace Provenance.Tests;

public class OrderSpaceTests
{
    [Fact]
    public void Ready_water_can_interrupt_ordinary_gathering_before_the_two_slot_stop()
    {
        // 600 Grade 4 Gemdraughts. The ingredients for 67 waters are ready, chamomile is still outstanding.
        const int free = 5, reserve = 2;
        var targets = new[] { new ScheduledTarget(44040, Supply.Gather, 200, 0) };
        var now = DateTimeOffset.UnixEpoch;
        Assert.False(FullBags.SlotStop(free, reserve, false));
        var decision = Interleave.Decide(targets, now, TimeSpan.FromMinutes(2), canCraft: false,
            makeRoom: OrderSpace.NearLimit(free, reserve));
        Assert.Equal(GatherMode.CraftForSpace, decision.Mode);
        Assert.Null(decision.NextWindow);
        var waiting = new GatheringWait();
        Assert.Equal(WaitAction.ChoosePlace, waiting.Next(decision, true, false, now, TimeSpan.FromMinutes(2), false));
        Assert.Equal(WaitAction.ContinueTrip, waiting.Next(decision, true, true, now, TimeSpan.FromMinutes(2), false));
        Assert.False(decision.YieldCrafting(67, false, false, false, false));
        Assert.True(decision.YieldCrafting(1, false, false, true, false));
        Assert.True(FullBags.SlotStop(reserve, reserve, false));
        Assert.False(OrderSpace.NearLimit(reserve, reserve));
        Assert.False(OrderSpace.NearLimit(6, reserve));
        Assert.True(OrderSpace.NearLimit(13, 10));
    }
}
