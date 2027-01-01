using System;
using System.Numerics;
using Provenance.Core.Logic.Appearance;
using Xunit;

namespace Provenance.Tests;

public sealed class MapLoadingLayoutTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1.5f)]
    [InlineData(2)]
    public void TheBarIsCentredJustBelowTheTopOfTheGame(float scale)
    {
        var bar = MapLoadingLayout.Place(new(1920, 1080), new Vector2(110, 14) * scale, scale);
        Assert.Equal(960, bar.Offset.X + bar.Size.X / 2);
        Assert.Equal(16 * scale, bar.Offset.Y);
        Assert.Equal(new Vector2(400, 32) * scale, bar.Size);
    }

    [Fact]
    public void LargeTextHasRoomEvenWithSmallControlsAndNarrowScreensKeepAMargin()
    {
        var large = MapLoadingLayout.Place(new(800, 600), new(300, 28), 0.5f);
        Assert.True(large.CaptionWidth >= 300);
        Assert.True(large.Size.Y > 28);
        var narrow = MapLoadingLayout.Place(new(240, 200), new(300, 28), 1);
        Assert.Equal(8, narrow.Offset.X);
        Assert.Equal(224, narrow.Size.X);
        Assert.Equal(Vector2.Zero, MapLoadingLayout.Place(new(32, 32), new(300, 28), 1).Size);
    }

    [Fact]
    public void TheProgressBarUsesOnlyFreeSpaceToTheRightOfTheLabel()
    {
        var standard = MapLoadingLayout.Place(new(1920, 1080), new(120, 20), 1);
        Assert.Equal(144, standard.TrackWidth);
        Assert.Equal(MathF.PI / 2, standard.SpinnerSweep(0.5f));
        var biggerText = MapLoadingLayout.Place(new(1920, 1080), new(245, 24), 1);
        Assert.InRange(biggerText.TrackWidth, 48, biggerText.CaptionWidth - 245 - 16);
        var narrow = MapLoadingLayout.Place(new(200, 300), new(130, 20), 1);
        Assert.Equal(0, narrow.TrackWidth);
        Assert.Equal(MathF.PI / 2, narrow.SpinnerSweep(0));
        Assert.Equal(MathF.PI, narrow.SpinnerSweep(0.5f));
        Assert.True(narrow.SpinnerSweep(0.99f) < MathF.Tau);
    }

    [Fact]
    public void TheFullLabelFitsAtFractionalScalesWithoutRoundingDown()
    {
        var bar = MapLoadingLayout.Place(new(530, 80), new(230, 40), 0.5f);
        Assert.True(bar.CaptionWidth >= 230, $"Only {bar.CaptionWidth} pixels available");
    }

    [Fact]
    public void TheRingTurnsOnceASecondAndStaysStillWithReducedMotion()
    {
        Assert.Equal(MathF.PI / 2, MapLoadingLayout.SpinnerStart(40.25, false));
        Assert.Equal(MathF.PI, MapLoadingLayout.SpinnerStart(40.5, false));
        Assert.Equal(MapLoadingLayout.SpinnerStart(0, true), MapLoadingLayout.SpinnerStart(40.5, true));
    }
}
