using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Gathering;

internal enum InstanceChange { Wait, Arrived, Failed }

internal sealed class CrowdChoice
{
    private readonly Dictionary<uint, DateTime> offered = new();

    public bool Offer(uint zone, int instance, int nearby, int threshold, DateTime now)
    {
        if (instance <= 0 || threshold <= 0 || nearby < threshold || offered.TryGetValue(zone, out var until) && now < until)
            return false;
        offered[zone] = now.AddHours(1);
        return true;
    }

    public static InstanceChange ObserveChange(int original, int destination, int observed, bool expired)
    {
        if (observed == destination) return InstanceChange.Arrived;
        if (expired || observed != 0 && observed != original) return InstanceChange.Failed;
        return InstanceChange.Wait;
    }

    /// <summary>The game's public instance numbers use the numbered area glyphs, one to nine.</summary>
    public static (int Index, int Instance)? Destination(IReadOnlyList<string> labels, int current)
    {
        for (var i = 0; i < labels.Count; i++)
        {
            foreach (var glyph in labels[i])
                if (glyph is >= '\uE0B1' and <= '\uE0B9' && glyph - '\uE0B0' != current)
                    return (i, glyph - '\uE0B0');
        }
        return null;
    }
}
