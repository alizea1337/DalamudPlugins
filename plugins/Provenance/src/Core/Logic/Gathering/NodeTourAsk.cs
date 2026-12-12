using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Provenance.Core.Logic.Gathering;

/// <summary>One bounded comparison of directed trips. The ordinary order stays available throughout.</summary>
internal sealed class NodeTourAsk
{
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(500);
    private readonly CancellationTokenSource stop = new(Budget);
    private readonly DateTime deadline;
    private readonly Vector3 start;
    private readonly Vector3[] points;
    private readonly List<Task<IReadOnlyList<float?>?>> columns = [];

    public NodeTourAsk(Vector3 start, IReadOnlyList<Vector3> points, DateTime now,
        Func<Vector3, IReadOnlyList<Vector3>, CancellationToken, Task<IReadOnlyList<float?>?>> estimate)
    {
        this.start = start;
        this.points = points.ToArray();
        deadline = now + Budget;
        if (points.Count is < 2 or > NodeTour.ExactLimit) return;
        for (var j = 0; j < points.Count; j++)
        {
            var from = new List<Vector3>(points.Count) { start };
            for (var i = 0; i < points.Count; i++)
                if (i != j) from.Add(points[i]);
            columns.Add(estimate(points[j], from, stop.Token));
        }
    }

    public bool Waiting(DateTime now)
        => now < deadline && !stop.IsCancellationRequested && columns.Any(c => !c.IsCompleted);

    /// <summary>False while waiting. A null result keeps the old order, including all unknown stops.</summary>
    public bool TryOrder(DateTime now, Vector3 here, IReadOnlyList<Vector3> current, out int[]? order)
    {
        order = null;
        if (now >= deadline || stop.IsCancellationRequested || columns.Count == 0
            || Vector3.DistanceSquared(start, here) > 4f || !points.SequenceEqual(current))
        {
            Cancel();
            return true;
        }
        if (columns.Any(c => !c.IsCompleted)) return false;
        var n = points.Length;
        var times = new float[n + 1, n];
        var complete = true;
        for (var j = 0; j < n; j++)
        {
            var column = columns[j];
            if (!column.IsCompletedSuccessfully || column.Result is not { } values || values.Count != n) return true;
            var k = 0;
            for (var i = 0; i <= n; i++)
            {
                if (i == j + 1) continue;
                var value = values[k++];
                if (value is not >= 0f) complete = false;
                times[i, j] = value ?? float.NaN;
            }
        }
        if (complete) order = NodeTour.ByTime(times);
        // Missing data cannot rule out a stop. If even the first leg is known to be blocked,
        // try another first and reassess from there, keeping all the remaining stops.
        if (order == null && float.IsPositiveInfinity(times[0, 0]))
            order = Enumerable.Range(0, n).OrderBy(i => float.IsPositiveInfinity(times[0, i])).ToArray();
        return true;
    }

    public void Cancel() => stop.Cancel();
}
