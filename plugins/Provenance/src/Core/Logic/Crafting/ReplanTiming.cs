using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Crafting;

internal static class ReplanTiming
{
    internal static (int Count, double Min, double Median, double Max)? Summary(IReadOnlyList<double> milliseconds)
    {
        if (milliseconds.Count == 0) return null;
        var sorted = milliseconds.Order().ToArray();
        var count = sorted.Length;
        var median = (sorted[(count - 1) / 2] + sorted[count / 2]) / 2;
        return (count, sorted[0], median, sorted[^1]);
    }
}
