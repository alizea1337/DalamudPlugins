using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

/// <summary>The drawn path belongs to the trip under way: full while it runs, faded out over a second once it ends, at once with reduced motion.</summary>
public class NavPathFadeTests
{
    [Fact]
    public void WithNoTripYetNothingIsDrawn()
    {
        var fade = new PathFade();
        Assert.Equal(0f, fade.Alpha(running: false, now: 10, reduceMotion: false));
    }

    [Fact]
    public void WhileATripRunsThePathIsDrawnInFull()
    {
        var fade = new PathFade();
        Assert.Equal(1f, fade.Alpha(true, 0, false));
        Assert.Equal(1f, fade.Alpha(true, 50, false));
    }

    [Fact]
    public void AfterTheTripEndsThePathFadesOutOverASecondThenIsGone()
    {
        var fade = new PathFade();
        fade.Alpha(true, 0, false);
        Assert.Equal(1f, fade.Alpha(false, 5, false));
        var half = fade.Alpha(false, 5.5, false);
        Assert.InRange(half, 0.01f, 0.99f);
        Assert.True(fade.Alpha(false, 5.9, false) < half);
        Assert.Equal(0f, fade.Alpha(false, 6.01, false));
        Assert.Equal(0f, fade.Alpha(false, 60, false));
    }

    [Fact]
    public void WithReducedMotionThePathIsDroppedAtOnce()
    {
        var fade = new PathFade();
        fade.Alpha(true, 0, true);
        Assert.Equal(0f, fade.Alpha(false, 5, true));
    }

    [Fact]
    public void ANewTripDrawsItsPathInFullAgain()
    {
        var fade = new PathFade();
        fade.Alpha(true, 0, false);
        fade.Alpha(false, 1, false);
        Assert.Equal(1f, fade.Alpha(true, 1.2, false));
    }
}
