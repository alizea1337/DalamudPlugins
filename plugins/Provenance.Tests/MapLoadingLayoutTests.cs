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
        Assert.Equal(new Vector2(336, 48) * scale, bar.Size);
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
    public void TheTrackSitsBelowTheStageAndStaysInsideTheCardAtBothWidths()
    {
        var standard = MapLoadingLayout.Place(new(1920, 1080), new(120, 20), 1);
        Assert.Equal(304, standard.TrackWidth);
        Assert.True(standard.TrackY >= standard.RowCentre + 10 + 4);
        Assert.True(standard.TrackY + 6 < standard.Size.Y);
        Assert.True(standard.FitsPercent(120, 32));
        var narrow = MapLoadingLayout.Place(new(200, 300), new(130, 20), 1);
        Assert.Equal(152, narrow.TrackWidth);
        Assert.False(narrow.FitsPercent(130, 32));
        Assert.True(narrow.TrackY >= narrow.RowCentre + 10 + 4);
    }

    [Fact]
    public void TheFullLabelFitsAtFractionalScalesWithoutRoundingDown()
    {
        var bar = MapLoadingLayout.Place(new(530, 80), new(230, 40), 0.5f);
        Assert.True(bar.CaptionWidth >= 230, $"Only {bar.CaptionWidth} pixels available");
    }

    [Fact]
    public void ThreeDotsRiseInSequenceAndStayStillWithReducedMotion()
    {
        for (var i = 0; i < 3; i++)
        {
            var peak = i * 0.15;
            Assert.Equal(1f, MapLoadingLayout.DotLift(peak, i, false), 4);
            Assert.True(MapLoadingLayout.DotLift(peak, (i + 1) % 3, false) < 0.6f);
            Assert.Equal(1f, MapLoadingLayout.DotLift(peak + 1.2, i, false), 4);
            Assert.Equal(0f, MapLoadingLayout.DotLift(peak + 0.6, i, false));
            Assert.Equal(0f, MapLoadingLayout.DotLift(peak, i, true));
            Assert.Equal(0f, MapLoadingLayout.DotLift(peak + 0.4, i, true));
        }
    }
}
