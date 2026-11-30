using System.Threading;
using Provenance.Core.Logic.Nav.Maps;
using Xunit;

namespace Provenance.Tests;

/// <summary>How many threads build maps, at which priority, for "Map building: gentle / normal / fast", counted in physical cores.</summary>
public class NavWorkerPlanTests
{
    // i9-12900KS: 8 performance cores with two threads each and 8 efficiency cores: 24 threads, 16 cores.
    private const int Logical = 24, Physical = 16, Efficiency = 8;

    [Fact]
    public void NormalIsHalfThePhysicalCoresAtLowPriority()
    {
        var plan = WorkerPlan.For(MapBuildSpeed.Normal, Logical, Physical, Efficiency);
        Assert.Equal(8, plan.Workers);
        Assert.Equal(ThreadPriority.BelowNormal, plan.Priority);
        Assert.False(plan.EfficiencyCoresOnly);
        // Without two threads per core the threads are the cores.
        Assert.Equal(4, WorkerPlan.For(MapBuildSpeed.Normal, 8, 8, 0).Workers);
        // Two threads per core: half the cores, not half the threads.
        Assert.Equal(4, WorkerPlan.For(MapBuildSpeed.Normal, 16, 8, 0).Workers);
    }

    [Fact]
    public void FastLeavesTwoPhysicalCoresForTheGame()
    {
        var plan = WorkerPlan.For(MapBuildSpeed.Fast, Logical, Physical, Efficiency);
        Assert.Equal(14, plan.Workers);
        Assert.Equal(ThreadPriority.BelowNormal, plan.Priority);
        Assert.Equal(6, WorkerPlan.For(MapBuildSpeed.Fast, 16, 8, 0).Workers);
    }

    [Fact]
    public void GentleWithoutEfficiencyCoresIsAQuarterAtTheLowestPriority()
    {
        var plan = WorkerPlan.For(MapBuildSpeed.Gentle, 16, 8, 0);
        Assert.Equal(2, plan.Workers);
        Assert.Equal(ThreadPriority.Lowest, plan.Priority);
        Assert.False(plan.EfficiencyCoresOnly);
    }

    [Fact]
    public void GentleOnEfficiencyCoresTakesMoreOfThemForTheSamePace()
    {
        // A quarter of 16 cores is 4 performance cores' worth; efficiency cores build a tile 1.38x slower, so
        // 4 x 1.38 = 5.5: 6 of the 8 efficiency cores, and no performance core.
        var plan = WorkerPlan.For(MapBuildSpeed.Gentle, Logical, Physical, Efficiency);
        Assert.Equal(6, plan.Workers);
        Assert.True(plan.EfficiencyCoresOnly);
        Assert.Equal(ThreadPriority.Lowest, plan.Priority);
        // 6 performance cores with two threads and 8 efficiency cores (a 13600K-like part): 14 cores, 3.5 x 1.38 = 4.8: 5.
        Assert.Equal(5, WorkerPlan.For(MapBuildSpeed.Gentle, 20, 14, 8).Workers);
    }

    [Theory]
    [InlineData(MapBuildSpeed.Gentle)]
    [InlineData(MapBuildSpeed.Normal)]
    [InlineData(MapBuildSpeed.Fast)]
    public void ThereIsAlwaysOneWorker(MapBuildSpeed speed)
    {
        Assert.Equal(1, WorkerPlan.For(speed, 1, 1, 0).Workers);
        Assert.Equal(1, WorkerPlan.For(speed, 0, 0, 0).Workers);
    }

    [Fact]
    public void AllCoresBeingEfficiencyCoresIsNoHybridChip()
        => Assert.False(WorkerPlan.For(MapBuildSpeed.Gentle, 8, 8, 8).EfficiencyCoresOnly);

    [Fact]
    public void NoMoreBuildersThanTheMemoryBudgetAllows()
    {
        // Each builder holds its own arrays and makes garbage at its own pace: the plan never goes above the cap.
        Assert.Equal(WorkerPlan.MostBuilders, WorkerPlan.For(MapBuildSpeed.Fast, 64, 64, 0).Workers);
        Assert.True(WorkerPlan.For(MapBuildSpeed.Fast, Logical, Physical, Efficiency).Workers <= WorkerPlan.MostBuilders);
    }
}
