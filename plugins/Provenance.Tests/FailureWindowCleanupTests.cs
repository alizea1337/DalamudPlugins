using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class FailureWindowCleanupTests
{
    [Fact]
    public void The_captured_window_closes_after_its_actor_disappears()
    {
        var cleanup = new FailureWindowCleanup(17, 42);
        var now = DateTime.UnixEpoch;
        var closes = 0;
        Assert.True(cleanup.Begin(now, 17, 0));
        Assert.False(cleanup.Finished(now, 17, 0, true, () => closes++));
        Assert.Equal(0, closes);
        Assert.False(cleanup.Finished(now.AddSeconds(1), 17, 0, false, () => closes++));
        Assert.Equal(1, closes);
        Assert.True(cleanup.Finished(now.AddSeconds(2), 0, 0, false, () => closes++));
        Assert.False(cleanup.Begin(now, 17, 99));
        Assert.False(cleanup.Begin(now, 18, 0));
        Assert.Equal(1, closes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_shop_failure_waits_for_the_other_purchase_until_it_clears_or_the_deadline_expires(bool clears)
    {
        var now = DateTime.UnixEpoch;
        var buyer = new object();
        var spending = new VendorSpending();
        spending.Order(100, 0, 1, 50, now, buyer);
        var cleanup = new FailureWindowCleanup(17, 42);
        Assert.True(cleanup.Begin(now, 17, 42));
        var closes = 0;
        bool Tick(int seconds, ushort window) => cleanup.Finished(now.AddSeconds(seconds), window, 42,
            spending.PendingItem != 0, () => closes++);

        Assert.False(Tick(0, 17));
        Assert.False(Tick(6, 17));
        Assert.Equal(0, closes);
        if (clears) Assert.Equal(ExchangeState.Received, spending.Read(1, now.AddSeconds(7), buyer));
        Assert.False(Tick(7, 17));
        Assert.Equal(clears ? 1 : 0, closes);
        Assert.True(Tick(8, clears ? (ushort)0 : (ushort)17));
        Assert.Equal(clears ? 1 : 0, closes);
        Assert.Equal(clears ? 0u : 100u, spending.PendingFor(buyer));
    }
}
