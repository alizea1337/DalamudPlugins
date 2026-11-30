using System.Threading;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

/// <summary>How many threads build maps, at which priority, for "Map building: gentle / normal / fast".</summary>
public class NavWorkerPlanTests
{
    [Fact]
    public void NormalIsHalfTheCoresAtLowPriority()
    {
        var plan = WorkerPlan.For(MapBuildSpeed.Normal, logical: 16, efficiency: 0);
        Assert.Equal(8, plan.Workers);
        Assert.Equal(ThreadPriority.BelowNormal, plan.Priority);
        Assert.False(plan.EfficiencyCoresOnly);
    }

    [Fact]
    public void FastLeavesTwoCoresForTheGame()
    {
        Assert.Equal(22, WorkerPlan.For(MapBuildSpeed.Fast, 24, 8).Workers);
        Assert.Equal(ThreadPriority.BelowNormal, WorkerPlan.For(MapBuildSpeed.Fast, 24, 8).Priority);
    }

    [Fact]
    public void GentleWithoutEfficiencyCoresIsAQuarterAtTheLowestPriority()
    {
        var plan = WorkerPlan.For(MapBuildSpeed.Gentle, 16, 0);
        Assert.Equal(4, plan.Workers);
        Assert.Equal(ThreadPriority.Lowest, plan.Priority);
        Assert.False(plan.EfficiencyCoresOnly);
    }

    [Fact]
    public void GentleOnEfficiencyCoresTakesMoreOfThemForTheSamePace()
    {
        // i9-12900KS: 24 logical, 8 of them efficiency cores. A quarter of the machine is 6 performance threads'
        // worth; efficiency cores build a tile 1.38x slower, so 6 x 1.38 = 8.3: all 8 of them, and no performance core.
        var plan = WorkerPlan.For(MapBuildSpeed.Gentle, 24, 8);
        Assert.Equal(8, plan.Workers);
        Assert.True(plan.EfficiencyCoresOnly);
        Assert.Equal(ThreadPriority.Lowest, plan.Priority);
        // 20 logical with 12 efficiency (a 13600K-like part): 5 x 1.38 = 6.9, rounded to 7.
        Assert.Equal(7, WorkerPlan.For(MapBuildSpeed.Gentle, 20, 12).Workers);
    }

    [Theory]
    [InlineData(MapBuildSpeed.Gentle)]
    [InlineData(MapBuildSpeed.Normal)]
    [InlineData(MapBuildSpeed.Fast)]
    public void ThereIsAlwaysOneWorker(MapBuildSpeed speed)
    {
        Assert.Equal(1, WorkerPlan.For(speed, 1, 0).Workers);
        Assert.Equal(1, WorkerPlan.For(speed, 0, 0).Workers);
    }

    [Fact]
    public void AllCoresBeingEfficiencyCoresIsNoHybridChip()
        => Assert.False(WorkerPlan.For(MapBuildSpeed.Gentle, 8, 8).EfficiencyCoresOnly);
}
