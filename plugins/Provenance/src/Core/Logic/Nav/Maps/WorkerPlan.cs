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
    /// The plan for a speed on a processor with <paramref name="logical"/> logical cores, <paramref name="efficiency"/>
    /// of them efficiency cores (0 when the processor has none or doesn't say):
    /// <list type="bullet">
    /// <item>Fast: all but two cores, below normal priority (the game's own threads still come first).</item>
    /// <item>Normal: half the cores, below normal priority.</item>
    /// <item>Gentle: a quarter of the machine's pace at the lowest priority. On a hybrid processor that is done on the
    /// efficiency cores alone, so every performance core stays with the game; as they build 1.38× slower, it takes
    /// 1.38× as many of them (at most all of them).</item>
    /// </list>
    /// </summary>
    public static WorkerPlan For(MapBuildSpeed speed, int logical, int efficiency)
    {
        logical = Math.Max(1, logical);
        switch (speed)
        {
            case MapBuildSpeed.Fast:
                return new WorkerPlan(Math.Max(1, logical - 2), ThreadPriority.BelowNormal, false);
            case MapBuildSpeed.Gentle:
                var quarter = logical / 4.0;
                if (efficiency > 0 && efficiency < logical)
                    return new WorkerPlan(Math.Clamp((int)Math.Round(quarter * EfficiencySlower, MidpointRounding.AwayFromZero), 1, efficiency), ThreadPriority.Lowest, true);
                return new WorkerPlan(Math.Max(1, (int)quarter), ThreadPriority.Lowest, false);
            default:
                return new WorkerPlan(Math.Max(1, logical / 2), ThreadPriority.BelowNormal, false);
        }
    }
}
