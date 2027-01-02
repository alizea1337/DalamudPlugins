using System;

namespace Provenance.Core.Logic.Gathering;

/// <summary>Per fresh node, including visits without a successful hit. GP used is the gross skill cost.</summary>
internal readonly record struct GatherSummary(int MinYield, int MaxYield, double MeanYield, double MeanGpUsed, double MeanEndGp)
{
    internal static GatherSummary From(ReadOnlySpan<GatherForecastSample> samples)
    {
        if (samples.IsEmpty) return default;
        var min = samples[0].Quantity;
        var max = min;
        long quantity = 0, spent = 0, end = 0;
        foreach (var sample in samples)
        {
            min = Math.Min(min, sample.Quantity);
            max = Math.Max(max, sample.Quantity);
            quantity += sample.Quantity;
            spent += sample.GpSpent;
            end += sample.EndGp;
        }
        var n = (double)samples.Length;
        return new(min, max, quantity / n, spent / n, end / n);
    }
}
