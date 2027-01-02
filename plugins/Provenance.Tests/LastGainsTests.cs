using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Orders.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

/// <summary>A run that ends while the bags can't be read goes by the last look at them: too little at worst, never too much.</summary>
public sealed class LastGainsTests
{
    private static StockGains Gained(int ore, int lumber = 0) => new(new Dictionary<uint, int> { [Ore] = 5 }, new Dictionary<uint, int>(),
        new Dictionary<uint, int> { [Ore] = 5 + ore, [Lumber] = lumber }, new Dictionary<uint, int>());

    private static bool[] DoneAfter(LastGains gains, StockGains? now)
    {
        var order = new Order { Lines = [new OrderLine(Ore, 99), new OrderLine(Lumber, 99)] };
        var read = gains.AtEnd(now);
        order.MarkDone(complete: false, read == null ? null : item => read.Of(item, hqOnly: false));
        return order.Lines.Select(l => l.Done).ToArray();
    }

    [Fact]
    public void What_was_finished_before_the_bags_went_unreadable_stays_done()
    {
        var gains = new LastGains();
        gains.Look(Gained(ore: 99, lumber: 40));
        gains.Look(null);
        Assert.Equal([true, false], DoneAfter(gains, now: null));
    }

    [Fact]
    public void A_run_that_never_could_read_the_bags_marks_nothing()
    {
        var gains = new LastGains();
        gains.Look(null);
        Assert.Equal([false, false], DoneAfter(gains, now: null));
    }

    [Fact]
    public void Gains_read_before_something_was_used_up_mark_nothing()
    {
        var gains = new LastGains();
        gains.Look(Gained(ore: 99));
        gains.Forget();
        gains.Look(null);
        Assert.Equal([false, false], DoneAfter(gains, now: null));
        gains.Look(Gained(ore: 20, lumber: 99));
        Assert.Equal([false, true], DoneAfter(gains, now: null));
    }

    [Fact]
    public void The_newest_look_counts_even_when_it_shows_less()
    {
        var gains = new LastGains();
        gains.Look(Gained(ore: 99));
        gains.Look(Gained(ore: 98));
        Assert.Equal([false, false], DoneAfter(gains, now: null));
    }

    [Fact]
    public void Bags_that_can_be_read_at_the_end_go_before_any_earlier_look()
    {
        var gains = new LastGains();
        gains.Look(Gained(ore: 99));
        Assert.Equal([false, true], DoneAfter(gains, Gained(ore: 98, lumber: 99)));
    }
}
