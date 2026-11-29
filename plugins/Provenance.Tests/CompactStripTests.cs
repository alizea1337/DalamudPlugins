using System.Collections.Generic;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class CompactStripTests
{
    // The modules' views in the order the modules are added: the order run, Cosmic Exploration, the custom deliveries,
    // the allied societies.
    private const int Order = 0, Cosmic = 1, Deliveries = 2, Tribes = 3;

    /// <summary>The four views as the modules describe themselves.</summary>
    /// <param name="orderIdle">The order run is back to idle (not going, and no result still showing).</param>
    /// <param name="cosmicSetUp">No order, and crafters ticked for Cosmic Exploration.</param>
    private static CompactClaim[] Claims(bool order = false, bool cosmic = false, bool deliveries = false, bool tribes = false,
        bool orderIdle = true, bool cosmicSetUp = false)
        => new[]
        {
            new CompactClaim(order, Holds: !orderIdle, LastLoop: null, SetUp: true),
            new CompactClaim(cosmic, Holds: false, LastLoop: null, SetUp: cosmicSetUp),
            new CompactClaim(deliveries, Holds: false, LastLoop: "deliveries", SetUp: false),
            new CompactClaim(tribes, Holds: false, LastLoop: "tribes", SetUp: false),
        };

    [Fact]
    public void TheOneUnderWayShows()
    {
        Assert.Equal(Order, CompactStrip.Pick(Claims(order: true, orderIdle: false), "tribes"));
        Assert.Equal(Cosmic, CompactStrip.Pick(Claims(cosmic: true), "deliveries"));
        Assert.Equal(Deliveries, CompactStrip.Pick(Claims(deliveries: true), "tribes"));
        Assert.Equal(Tribes, CompactStrip.Pick(Claims(tribes: true, cosmicSetUp: true), "deliveries"));
    }

    [Fact]
    public void AnOrderRunThatEndedKeepsTheStripWhileItsResultShows()
    {
        // Finished or stopped: not under way, not idle. The loop run before it doesn't take the strip back.
        Assert.Equal(Order, CompactStrip.Pick(Claims(orderIdle: false, cosmicSetUp: true), "tribes"));
        Assert.Equal(Order, CompactStrip.Pick(Claims(orderIdle: false), "deliveries"));
    }

    [Fact]
    public void WithNothingGoingTheLoopRunLastShows()
    {
        Assert.Equal(Deliveries, CompactStrip.Pick(Claims(cosmicSetUp: true), "deliveries"));
        Assert.Equal(Tribes, CompactStrip.Pick(Claims(cosmicSetUp: true), "tribes"));
    }

    [Fact]
    public void CosmicShowsWhenSetUpWhateverRanLastButTheDeliveriesAndTheSocieties()
    {
        Assert.Equal(Cosmic, CompactStrip.Pick(Claims(cosmicSetUp: true), ""));
        Assert.Equal(Cosmic, CompactStrip.Pick(Claims(cosmicSetUp: true), "cosmic"));
        Assert.Equal(Cosmic, CompactStrip.Pick(Claims(cosmicSetUp: true), "order"));
        // Having run last is not enough for it: with an order, or no crafter ticked, the order run's strip shows.
        Assert.Equal(Order, CompactStrip.Pick(Claims(), "cosmic"));
    }

    [Fact]
    public void TheOrderRunShowsWhenNothingElseHasAnythingToShow()
    {
        Assert.Equal(Order, CompactStrip.Pick(Claims(), ""));
        Assert.Equal(Order, CompactStrip.Pick(Claims(), "order"));
        Assert.Equal(Order, CompactStrip.Pick(Claims(), null));
    }

    [Fact]
    public void NoViewNoStrip()
    {
        Assert.Equal(-1, CompactStrip.Pick(new List<CompactClaim>(), "tribes"));
        Assert.Equal(-1, CompactStrip.Pick(new[] { new CompactClaim(false, false, "tribes", false) }, "deliveries"));
    }

    /// <summary>
    /// The choice as the window made it before the modules brought their own views (four conditions that named each
    /// loop), for every state: which are under way (even several at once, which never happens), whether the order run
    /// is idle, what ran last, and whether Cosmic Exploration is set up.
    /// </summary>
    [Fact]
    public void TheChoiceIsTheOneTheWindowMadeBeforeForEveryState()
    {
        foreach (var lastLoop in new[] { "", "order", "cosmic", "deliveries", "tribes" })
            for (var bits = 0; bits < 64; bits++)
            {
                bool order = (bits & 1) != 0, cosmic = (bits & 2) != 0, deliveries = (bits & 4) != 0, tribes = (bits & 8) != 0;
                bool idle = (bits & 16) != 0, setUp = (bits & 32) != 0;
                if (order && idle) continue; // a run under way is never idle

                var tribeStrip = tribes || !cosmic && !deliveries && idle && lastLoop == "tribes";
                var deliveryStrip = deliveries || !cosmic && !tribes && idle && lastLoop == "deliveries";
                var cosmicStrip = cosmic || !deliveryStrip && !tribeStrip && idle && setUp;
                var before = tribeStrip ? Tribes : deliveryStrip ? Deliveries : cosmicStrip ? Cosmic : Order;

                var now = CompactStrip.Pick(Claims(order, cosmic, deliveries, tribes, idle, setUp), lastLoop);
                Assert.True(before == now, $"last \"{lastLoop}\", order {order}, cosmic {cosmic}, deliveries {deliveries}, tribes {tribes}, idle {idle}, set up {setUp}: was {before}, is {now}");
            }
    }
}
