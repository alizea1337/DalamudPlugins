using Provenance.Core.Logic.Fishing;
using Xunit;

namespace Provenance.Tests;

/// <summary>The ocean voyage's stop facts the fish timer and the Ocean module share (IKDTimeDefine, IKDSpot).</summary>
public class VoyageStopsTests
{
    [Theory]
    [InlineData((byte)1, VoyageTime.Night)]
    [InlineData((byte)2, VoyageTime.Day)]
    [InlineData((byte)3, VoyageTime.Sunset)]
    [InlineData((byte)0, VoyageTime.Unknown)]
    [InlineData((byte)4, VoyageTime.Unknown)]
    [InlineData(null, VoyageTime.Unknown)]
    public void The_stops_time_of_day_comes_from_the_games_time_define(byte? timeOfDay, VoyageTime expected)
        => Assert.Equal(expected, VoyageStops.TimeOfDay(timeOfDay));

    [Fact]
    public void The_spectral_current_fishes_the_stops_second_hole()
    {
        Assert.Equal(237u, VoyageStops.Hole(237, 238, spectral: false));
        Assert.Equal(238u, VoyageStops.Hole(237, 238, spectral: true));
    }
}
