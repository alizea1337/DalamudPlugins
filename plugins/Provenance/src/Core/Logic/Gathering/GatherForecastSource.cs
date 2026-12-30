using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Gathering;

internal static class GatherForecastSource
{
    // One ordinary open-world slot. Prefer a regular node we can use, then the lowest level.
    // Hidden items need extra slot and unlock information the catalogue cannot supply.
    public static GatherPoint? Find(IReadOnlyList<GatherPoint> points, uint job, int level = int.MaxValue)
    {
        if (job is not (16 or 17)) return null;
        GatherPoint? best = null;
        for (var i = 0; i < points.Count; i++)
        {
            var node = points[i];
            if (node.ClassJobId != job || node.Hidden || node.GatheringItemLevel == 0 || node.Level <= 0 || node.Level > level)
                continue;
            if (best == null || best.Timed && !node.Timed || best.Timed == node.Timed && node.Level < best.Level)
                best = node;
        }
        return best;
    }
}
