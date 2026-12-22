using System;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

/// <summary>The memory budget of map building: a collection now and then, never one per tile.</summary>
public class NavMemoryGuardTests
{
    private sealed class World
    {
        public long Heap = 1000;
        public TimeSpan Now;
        public int Collections;
        /// <summary>What a collection leaves of the heap.</summary>
        public long AfterCollect = 1000;
        /// <summary>A background collection finishes (false: still running when the guard looks).</summary>
        public bool Finishes = true;
        public int Finished;
        public long Settled = 1000;

        public MemoryGuard Guard(long budget = 500)
            => new(budget, TimeSpan.FromSeconds(10), () => Heap, () =>
            {
                Collections++;
                if (!Finishes) return;
                Heap = AfterCollect;
                Settled = AfterCollect;
                Finished++;
            }, () => Finished, () => Settled, () => Now, ms => Now += TimeSpan.FromMilliseconds(ms));
    }

    [Fact]
    public void UnderTheBudgetNothingHappens()
    {
        var w = new World();
        var guard = w.Guard();
        w.Heap = 1400;
        Assert.False(guard.Check());
        Assert.Equal(0, w.Collections);
    }

    [Fact]
    public void OverTheBudgetOneCollectionThenNoneForTenSeconds()
    {
        var w = new World();
        var guard = w.Guard();
        w.Heap = 1600;
        Assert.True(guard.Check());
        Assert.Equal(1, w.Collections);
        // Every tile after it, the heap over the budget again at once: no further collection until the gap is over.
        for (var tile = 0; tile < 100; tile++)
        {
            w.Heap = 1700;
            w.Now += TimeSpan.FromMilliseconds(50);
            Assert.False(guard.Check());
        }
        Assert.Equal(1, w.Collections);
        w.Now += TimeSpan.FromSeconds(10);
        Assert.True(guard.Check());
        Assert.Equal(2, w.Collections);
    }

    [Fact]
    public void GrowthThatACollectionDoesNotTakeBackMovesTheBaseline()
    {
        // Other plugins, or the maps themselves: the heap stays high after a collection. That level is the new start.
        var w = new World { AfterCollect = 1800 };
        var guard = w.Guard();
        w.Heap = 1800;
        Assert.True(guard.Check());
        w.Now += TimeSpan.FromSeconds(30);
        w.Heap = 2000;
        Assert.False(guard.Check());
        Assert.Equal(1, w.Collections);
        w.Heap = 2400;
        Assert.True(guard.Check());
    }

    [Fact]
    public void ACollectionStillRunningDoesNotMoveTheBaseline()
    {
        // The heap read while a background collection runs is mostly garbage: taking it as the new start would stop
        // every later collection.
        var w = new World { Finishes = false };
        var guard = w.Guard();
        w.Heap = 1900;
        Assert.True(guard.Check());
        w.Now += TimeSpan.FromSeconds(11);
        Assert.True(guard.Check());
        Assert.Equal(2, w.Collections);
    }

    [Fact]
    public void ACollectionIsWaitedForAtMostASecond()
    {
        var w = new World { AfterCollect = 1600 };
        var guard = w.Guard();
        w.Heap = 1600;
        var before = w.Now;
        Assert.True(guard.Check());
        Assert.True(w.Now - before <= TimeSpan.FromSeconds(1.1));
    }

    [Fact]
    public void NoBudgetNoCollections()
    {
        var w = new World();
        var guard = w.Guard(budget: 0);
        w.Heap = 1_000_000;
        Assert.False(guard.Check());
        Assert.Equal(0, w.Collections);
    }
}

/// <summary>A change in the zone's switched colliders is acted on only once it has held for a while.</summary>
public class NavSteadyChangeTests
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);

    [Fact]
    public void TheFirstValueIsTakenAsItIs()
    {
        var watch = new SteadyChange(Settle);
        Assert.False(watch.Observe(1, TimeSpan.Zero));
        Assert.False(watch.Observe(1, TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public void AChangeThatHoldsIsActedOnOnce()
    {
        var watch = new SteadyChange(Settle);
        watch.Observe(1, TimeSpan.Zero);
        Assert.False(watch.Observe(2, TimeSpan.FromSeconds(4)));
        Assert.False(watch.Observe(2, TimeSpan.FromSeconds(8)));
        Assert.True(watch.Observe(2, TimeSpan.FromSeconds(14)));
        Assert.False(watch.Observe(2, TimeSpan.FromSeconds(18)));
        Assert.False(watch.Observe(2, TimeSpan.FromSeconds(300)));
    }

    [Fact]
    public void AColliderThatKeepsSwitchingIsNeverActedOn()
    {
        var watch = new SteadyChange(Settle);
        watch.Observe(1, TimeSpan.Zero);
        for (var i = 1; i < 100; i++)
            Assert.False(watch.Observe((ulong)(i % 2 + 1), TimeSpan.FromSeconds(4 * i)));
    }

    [Fact]
    public void ResetTakesANewValueWithoutActing()
    {
        var watch = new SteadyChange(Settle);
        watch.Observe(1, TimeSpan.Zero);
        watch.Observe(2, TimeSpan.FromSeconds(1));
        watch.Reset(3);
        Assert.False(watch.Observe(3, TimeSpan.FromSeconds(30)));
    }
}

/// <summary>A zone whose map failed is read again twice, and then left alone.</summary>
public class NavFailedVisitRetryTests
{
    private static readonly MapLayoutKey Zone = new(133, 0, 0, 0), Other = new(148, 0, 0, 0);

    private static bool Due(FailedVisitRetry retry, MapPhase phase, double seconds, MapLayoutKey? zone = null)
        => retry.Due(phase, zone ?? Zone, TimeSpan.FromSeconds(seconds));

    [Fact]
    public void AFailedVisitIsReadAgainAfterFifteenSecondsAndOnceMoreAMinuteLater()
    {
        var retry = new FailedVisitRetry();
        Assert.False(Due(retry, MapPhase.Reading, 0));
        Assert.False(Due(retry, MapPhase.Failed, 10));
        Assert.False(Due(retry, MapPhase.Failed, 24));
        Assert.True(Due(retry, MapPhase.Failed, 25));
        // The new read runs, and fails like the first.
        Assert.False(Due(retry, MapPhase.Reading, 25.25));
        Assert.False(Due(retry, MapPhase.Building, 25.5));
        Assert.False(Due(retry, MapPhase.Failed, 26));
        Assert.False(Due(retry, MapPhase.Failed, 84));
        Assert.True(Due(retry, MapPhase.Failed, 85));
        Assert.False(Due(retry, MapPhase.Reading, 85.25));
        for (var t = 86; t < 10_000; t += 7) Assert.False(Due(retry, MapPhase.Failed, t));
    }

    [Fact]
    public void AnotherZoneOrAMapThatGotDoneStartsOver()
    {
        var retry = new FailedVisitRetry();
        Assert.False(Due(retry, MapPhase.Failed, 0));
        Assert.True(Due(retry, MapPhase.Failed, 15));
        Assert.False(Due(retry, MapPhase.Failed, 16, Other));
        Assert.False(Due(retry, MapPhase.Failed, 30, Other));
        Assert.True(Due(retry, MapPhase.Failed, 31, Other));
        Assert.False(Due(retry, MapPhase.Ready, 33, Other));
        Assert.False(Due(retry, MapPhase.Failed, 40, Other));
        Assert.False(Due(retry, MapPhase.Failed, 54, Other));
        Assert.True(Due(retry, MapPhase.Failed, 55, Other));
    }
}
