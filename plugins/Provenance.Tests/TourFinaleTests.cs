using Provenance.Core.Logic.Tour;
using Xunit;

namespace Provenance.Tests;

public class TourFinaleTests
{
    [Fact]
    public void TheWholeFinaleTakesUnderTwoSeconds()
    {
        Assert.InRange(TourFinale.Seconds, 1.4, 1.8);
        Assert.False(TourFinale.Over(TourFinale.Seconds - 0.01, reduceMotion: false));
        Assert.True(TourFinale.Over(TourFinale.Seconds, reduceMotion: false));
    }

    [Fact]
    public void WithReduceMotionItIsAPlainShortCrossFade()
    {
        Assert.True(TourFinale.Over(TourFinale.CrossFadeSeconds, reduceMotion: true));
        Assert.False(TourFinale.Over(TourFinale.CrossFadeSeconds - 0.01, reduceMotion: true));
        Assert.Equal(0.2, TourFinale.CrossFadeSeconds, 3);
        Assert.Equal(1f, TourFinale.CrossFade(0));
        Assert.InRange(TourFinale.CrossFade(0.1), 0.01f, 0.99f);
        Assert.Equal(0f, TourFinale.CrossFade(0.2));
    }

    // ------------------------------------------------------------------ gather

    [Fact]
    public void TheDoneStepGathersAwayQuickestFirst()
    {
        // Part 0 leaves first: at any moment it's at least as far gone as the parts after it.
        for (var t = 0.0; t <= TourFinale.GatherSeconds; t += 0.02)
            for (var i = 1; i < 4; i++)
                Assert.True(TourFinale.Gather(t, i).Alpha >= TourFinale.Gather(t, i - 1).Alpha - 1e-4f);
        Assert.Equal((1f, 0f), TourFinale.Gather(0, 0));
        for (var i = 0; i < 4; i++) Assert.Equal(0f, TourFinale.Gather(TourFinale.GatherSeconds, i).Alpha);
    }

    [Fact]
    public void TheTicksGlowDrawsInWhileTheRestLeaves()
    {
        Assert.Equal(0f, TourFinale.GlowIn(0));
        Assert.True(TourFinale.GlowIn(TourFinale.GatherSeconds / 2) > 0f);
        Assert.Equal(1f, TourFinale.GlowIn(TourFinale.GatherSeconds));
    }

    // ------------------------------------------------------------------ open

    [Fact]
    public void TheCircleOpensFromRestAndLandsSoftly()
    {
        Assert.Equal(0f, TourFinale.Open(TourFinale.GatherSeconds));
        var start = TourFinale.Open(TourFinale.GatherSeconds + 0.02);
        var middle = TourFinale.Open(TourFinale.GatherSeconds + TourFinale.OpenSeconds / 2);
        Assert.True(start < 0.05f, "it starts from rest, not with a jump");
        Assert.InRange(middle, 0.3f, 0.95f);
        Assert.Equal(1f, TourFinale.Open(TourFinale.GatherSeconds + TourFinale.OpenSeconds));
        var last = 0f;
        for (var t = 0.0; t <= TourFinale.Seconds; t += 0.01)
        {
            var o = TourFinale.Open(t);
            Assert.True(o >= last - 1e-5f, $"the circle shrank at {t:0.00}s");
            Assert.InRange(o, 0f, 1f);
            last = o;
        }
    }

    [Fact]
    public void TheTickHandsOverToTheLightEarlyInTheOpening()
    {
        Assert.Equal(1f, TourFinale.TickLeft(TourFinale.GatherSeconds).Alpha);
        Assert.Equal(0f, TourFinale.TickLeft(TourFinale.GatherSeconds + TourFinale.OpenSeconds * 0.6).Alpha);
    }

    // ------------------------------------------------------------------ settle

    [Fact]
    public void TheSidebarRowsComeInTopToBottom()
    {
        var differed = false;
        for (var t = 0.0; t <= TourFinale.Seconds; t += 0.01)
            for (var i = 1; i < 12; i++)
            {
                var above = TourFinale.Row(t, i - 1);
                var below = TourFinale.Row(t, i);
                Assert.True(below.Alpha <= above.Alpha + 1e-4f);
                differed |= above.Alpha - below.Alpha > 0.05f;
            }
        Assert.True(differed);
    }

    [Fact]
    public void EveryRowIsInPlaceWhenTheFinaleEnds()
    {
        for (var i = 0; i < 40; i++) Assert.Equal((1f, 0f), TourFinale.Row(TourFinale.Seconds, i));
        Assert.Equal(0f, TourFinale.Row(0, 0).Alpha);
    }

    [Fact]
    public void ThePageComesInAfterTheCircleHasMostlyOpened()
    {
        Assert.True(TourFinale.Open(TourFinale.PageAt) > 0.8f);
        Assert.True(TourFinale.PageAt + 0.3 <= TourFinale.Seconds);
    }

    [Fact]
    public void TheShimmerRunsOnceAndThenEverythingIsStill()
    {
        Assert.Null(TourFinale.Shimmer(TourFinale.ShimmerAt - 0.01));
        var a = TourFinale.Shimmer(TourFinale.ShimmerAt + 0.1)!.Value;
        var b = TourFinale.Shimmer(TourFinale.ShimmerAt + 0.3)!.Value;
        Assert.True(b.Position > a.Position);
        Assert.Null(TourFinale.Shimmer(TourFinale.Seconds));
    }
}
