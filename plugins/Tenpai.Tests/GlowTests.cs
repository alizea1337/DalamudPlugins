using TableUI.Logic;
using Xunit;

namespace Tenpai.Tests;

public class GlowTests
{
    [Fact]
    public void The_outline_closes_in_on_the_tile_when_advice_appears()
    {
        var first = Glow.At(0, motion: true);
        Assert.Equal(0f, first.Alpha, 3);
        Assert.Equal(Glow.EnterInset, first.Inset, 3);
        var settled = Glow.At(Glow.EnterMs, motion: true);
        Assert.Equal(1f, settled.Alpha, 3);
        Assert.Equal(0f, settled.Inset, 3);
    }

    [Fact]
    public void A_ring_breathes_outward_once_settled()
    {
        var start = Glow.At(Glow.EnterMs, motion: true);
        var half = Glow.At(Glow.EnterMs + Glow.PulseMs / 2, motion: true);
        Assert.Equal(0f, start.RingOffset, 3);
        Assert.Equal(Glow.RingReach / 2, half.RingOffset, 3);
        Assert.True(half.RingAlpha < start.RingAlpha && half.RingAlpha > 0);
        Assert.Equal(start.RingOffset, Glow.At(Glow.EnterMs + Glow.PulseMs, motion: true).RingOffset, 3);
    }

    [Fact]
    public void Without_motion_the_outline_is_still_and_shown_at_once()
    {
        foreach (var ms in new[] { 0.0, 100, 900, 5000 })
        {
            var f = Glow.At(ms, motion: false);
            Assert.Equal(new GlowFrame(0, 1, 0, 0, 0), f);
        }
    }

    [Fact]
    public void The_entrance_starts_again_only_when_the_target_moves_or_comes_back()
    {
        var spot = new Spotlight();
        Assert.Equal(0, spot.Age(100, 100, 40, 52, now: 1000));
        Assert.Equal(500, spot.Age(101, 100, 40, 52, now: 1500));
        Assert.Equal(0, spot.Age(160, 100, 40, 52, now: 1600));
        spot.Hide();
        Assert.Equal(0, spot.Age(160, 100, 40, 52, now: 2000));
    }
}
