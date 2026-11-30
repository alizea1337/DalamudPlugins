using System;
using System.Threading;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>The setting "Map building": how much of the PC map building may take while you play.</summary>
public enum MapBuildSpeed : byte
{
    Gentle,
    Normal,
    Fast,
}

/// <summary>How many threads build a zone's map, at which priority, and whether they keep to the efficiency cores.</summary>
/// <param name="EfficiencyCoresOnly">The builders are kept on the efficiency cores of a hybrid processor (a hint the system may ignore).</param>
public readonly record struct WorkerPlan(int Workers, ThreadPriority Priority, bool EfficiencyCoresOnly)
{
    /// <summary>Measured on the bench: an efficiency core builds a tile this many times slower than a performance core.</summary>
    public const double EfficiencySlower = 1.38;

    /// <summary>
    /// The most builders at any speed: the memory budget. Each builder keeps its own arrays and makes DotRecast's garbage
    /// at its own pace, and the managed heap's peak while a big zone builds grows with their number.
    /// </summary>
    public const int MostBuilders = 14;

    /// <summary>
    /// The plan for a speed on a processor with <paramref name="logical"/> threads on <paramref name="physical"/> cores,
    /// <paramref name="efficiency"/> of them efficiency cores (0 when the processor has none or doesn't say). Counted in
    /// cores, not threads: two threads of one core share it.
    /// <list type="bullet">
    /// <item>Fast: all cores but two, below normal priority (the game's own threads still come first).</item>
    /// <item>Normal: half the cores, below normal priority.</item>
    /// <item>Gentle: a quarter of the machine's pace at the lowest priority. On a hybrid processor that is done on the
    /// efficiency cores alone, so every performance core stays with the game; as they build 1.38× slower, it takes
    /// 1.38× as many of them (at most all of them).</item>
    /// </list>
    /// Never more than <see cref="MostBuilders"/>.
    /// </summary>
    public static WorkerPlan For(MapBuildSpeed speed, int logical, int physical, int efficiency)
    {
        var cores = Math.Max(1, physical > 0 ? Math.Min(physical, Math.Max(1, logical)) : logical);
        var plan = speed switch
        {
            MapBuildSpeed.Fast => new WorkerPlan(cores - 2, ThreadPriority.BelowNormal, false),
            MapBuildSpeed.Gentle when efficiency > 0 && efficiency < cores
                => new WorkerPlan(Math.Min(efficiency, (int)Math.Round(cores / 4.0 * EfficiencySlower, MidpointRounding.AwayFromZero)), ThreadPriority.Lowest, true),
            MapBuildSpeed.Gentle => new WorkerPlan(cores / 4, ThreadPriority.Lowest, false),
            _ => new WorkerPlan(cores / 2, ThreadPriority.BelowNormal, false),
        };
        return plan with { Workers = Math.Clamp(plan.Workers, 1, MostBuilders) };
    }
}
