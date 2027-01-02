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

    /// <param name="now">The look at the very end, as far as the bags can be read then.</param>
    private static bool[] DoneAfter(LastGains gains, StockGains? now, StockGains? bags = null)
    {
        var order = new Order { Lines = [new OrderLine(Ore, 99), new OrderLine(Lumber, 99)] };
        gains.Look(now, bags);
        order.MarkDone(complete: false, item => gains.Of(item, hqOnly: false));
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

    /// <summary>
    /// The saddlebag's pages went away after the last full look. What was in it at the start then counts as missing, and hides what
    /// was made since; what the full look saw is made all the same.
    /// </summary>
    [Fact]
    public void A_look_without_the_saddlebag_takes_nothing_from_the_full_look_before_it()
    {
        var gains = new LastGains();
        gains.Look(Gained(ore: 99));
        gains.Look(null, bags: Gained(ore: 0, lumber: 40));
        Assert.Equal([true, false], DoneAfter(gains, now: null));
        // What was made after the pages went away still counts as far as the bags show it.
        gains.Look(null, bags: Gained(ore: 0, lumber: 99));
        Assert.Equal([true, true], DoneAfter(gains, now: null));
        Assert.Equal([true, false], DoneAfter(gains, now: null, bags: Gained(ore: 0, lumber: 98)));
        // The saddlebag is back: only what is there now counts.
        Assert.Equal([false, false], DoneAfter(gains, Gained(ore: 98, lumber: 98)));
    }

    [Fact]
    public void Gains_read_with_or_without_the_saddlebag_are_forgotten_together()
    {
        var gains = new LastGains();
        gains.Look(Gained(ore: 99));
        gains.Look(null, bags: Gained(ore: 0, lumber: 99));
        gains.Forget();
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
