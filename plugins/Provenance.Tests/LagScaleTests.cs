using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class LagScaleTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(16.7, 1)]
    [InlineData(33, 1)]
    [InlineData(49.5, 1.5)]
    [InlineData(66, 2)]
    [InlineData(99, 3)]
    [InlineData(500, 3)]
    [InlineData(double.PositiveInfinity, 3)]
    [InlineData(double.NaN, 1)]
    [InlineData(-5, 1)]
    public void TheFactorIsFrameTimeOverTheNormalOneClampedToOneAndThree(double averageMs, double factor)
        => Assert.Equal(factor, LagScale.Factor(averageMs), 6);

    [Fact]
    public void ABoundStretchesButStaysFinite()
    {
        Assert.Equal(45, LagScale.Bound(45, 16), 6);
        Assert.Equal(135, LagScale.Bound(45, 1000), 6);
        Assert.True(double.IsFinite(LagScale.Bound(90, double.PositiveInfinity)));
    }

    [Fact]
    public void AverageStartsAtANormalFrameAndFollowsSustainedSlowFrames()
    {
        var average = new FrameAverage();
        Assert.True(average.Milliseconds <= LagScale.NormalFrameMs);
        for (var i = 0; i < 2000; i++) average.Add(0.1);   // 200 s at 10 fps
        Assert.InRange(average.Milliseconds, 95, 101);
        for (var i = 0; i < 20000; i++) average.Add(0.016);
        Assert.InRange(average.Milliseconds, 15, 18);
    }

    [Fact]
    public void OneLongHitchOrALoadingScreenBarelyMovesTheAverage()
    {
        var average = new FrameAverage();
        for (var i = 0; i < 600; i++) average.Add(0.016);
        average.Add(30);   // a loading screen's frame
        Assert.True(LagScale.Factor(average.Milliseconds) <= 1.0 + 1e-9, $"{average.Milliseconds} ms");
        average.Add(double.NaN);
        average.Add(-1);
        Assert.True(double.IsFinite(average.Milliseconds));
    }
}
