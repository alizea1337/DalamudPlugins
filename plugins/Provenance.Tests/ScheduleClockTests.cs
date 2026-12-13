using System;
using Provenance.Core.Logic.Timing;
using Xunit;

namespace Provenance.Tests;

public sealed class ScheduleClockTests
{
    private const long Closes = (24L * 420000 + 20) * 175;

    [Theory]
    [InlineData(-60, 120, true)]
    [InlineData(60, -120, false)]
    [InlineData(0, -120, false)]
    public void Server_time_decides_the_window_even_when_the_pc_is_wrong(int seconds, int skew, bool open)
    {
        var local = DateTimeOffset.FromUnixTimeSeconds(Closes + seconds + skew);
        var clock = new ScheduleClock();
        clock.Sample(true, Closes + seconds, local);
        var now = clock.At(local);
        Assert.Equal(open, Eorzea.IsUp(Eorzea.Window(1600, 400), now));
        Assert.Equal(local.AddSeconds(3), ScheduleClock.Translate(now.AddSeconds(3), now, local));
        Assert.Equal(now.AddSeconds(10), ScheduleClock.Translate(local.AddSeconds(10), local, now));
    }

    [Fact]
    public void Missing_samples_during_a_zone_change_keep_the_server_offset_until_the_clock_returns()
    {
        var local = DateTimeOffset.FromUnixTimeSeconds(Closes + 60);
        var clock = new ScheduleClock();
        long Read(long seconds, int elapsed)
        {
            var pc = local.AddSeconds(elapsed);
            clock.Sample(true, seconds, pc);
            return clock.At(pc).ToUnixTimeSeconds();
        }

        Assert.Equal(Closes - 60, Read(Closes - 60, 0));
        Assert.Equal(Closes - 55, Read(0, 5));
        Assert.Equal(Closes - 50, Read(0, 10));
        Assert.Equal(Closes - 44, Read(Closes - 44, 15));
        Assert.Equal(Closes - 39, Read(0, 20));

        clock.Sample(false, 0, local.AddSeconds(25));
        Assert.Equal(Closes + 90, Read(0, 30));
    }

    [Fact]
    public void A_clock_correction_invalidates_an_otherwise_fresh_fishing_forecast()
    {
        var clock = DateTimeOffset.FromUnixTimeSeconds(Closes);
        var lifetime = TimeSpan.FromSeconds(20);
        Assert.False(ScheduleClock.Fresh(clock.AddMinutes(2), clock, TimeSpan.FromSeconds(1), lifetime));
        Assert.False(ScheduleClock.Fresh(clock, clock.AddMinutes(2), TimeSpan.FromSeconds(1), lifetime));
        Assert.False(ScheduleClock.Fresh(clock, clock.AddSeconds(1), lifetime, lifetime));
        Assert.True(ScheduleClock.Fresh(clock, clock.AddSeconds(1), TimeSpan.FromSeconds(1), lifetime));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MaxValue)]
    public void Unavailable_time_uses_the_local_clock(long bad)
    {
        var local = DateTimeOffset.FromUnixTimeSeconds(Closes);
        var clock = new ScheduleClock();
        clock.Sample(true, bad, local);
        Assert.Equal(local, clock.At(local));
    }
}
