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
        var now = ScheduleClock.At(Closes + seconds, local);
        Assert.Equal(open, Eorzea.IsUp(Eorzea.Window(1600, 400), now));
        Assert.Equal(local.AddSeconds(3), ScheduleClock.Translate(now.AddSeconds(3), now, local));
        Assert.Equal(now.AddSeconds(10), ScheduleClock.Translate(local.AddSeconds(10), local, now));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MaxValue)]
    public void Unavailable_time_uses_the_local_clock(long bad)
    {
        var local = DateTimeOffset.FromUnixTimeSeconds(Closes);
        Assert.Equal(local, ScheduleClock.At(bad, local));
    }
}
