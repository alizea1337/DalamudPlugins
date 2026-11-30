using System;
using System.Threading;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// The memory budget of map building. DotRecast leaves a few megabytes of garbage per tile, much of it big arrays the
/// collector only takes back now and then; over the budget, the builder that notices asks for one background collection
/// and waits for it at most a second (the others go on). Then nothing more for <c>gap</c>, however many tiles go by.
/// What a collection leaves behind is live (the maps, other plugins' data) and becomes the new start, so growth that
/// is not garbage never brings another collection.
/// </summary>
public sealed class MemoryGuard
{
    private const int WaitMs = 1000;
    private const int PollMs = 20;

    private readonly long budget;
    private readonly TimeSpan gap;
    private readonly Func<long> heap;
    private readonly Action collect;
    private readonly Func<int> finished;
    private readonly Func<long> settled;
    private readonly Func<TimeSpan> now;
    private readonly Action<int> sleep;
    private readonly object gate = new();
    private long baseline;
    private TimeSpan? last;
    private int busy;

    /// <param name="budget">Growth over the heap at the start (or after the last collection) allowed; 0 or less: none.</param>
    /// <param name="heap">The managed heap now, garbage included.</param>
    /// <param name="collect">Asks for a collection (in game a background one).</param>
    /// <param name="finished">How many full collections have finished so far (in game <c>GC.CollectionCount(2)</c>).</param>
    /// <param name="settled">The heap as the last finished collection left it (in game <c>GC.GetGCMemoryInfo().HeapSizeBytes</c>).</param>
    public MemoryGuard(long budget, TimeSpan gap, Func<long> heap, Action collect, Func<int> finished, Func<long> settled, Func<TimeSpan> now, Action<int> sleep)
    {
        this.budget = budget;
        this.gap = gap;
        this.heap = heap;
        this.collect = collect;
        this.finished = finished;
        this.settled = settled;
        this.now = now;
        this.sleep = sleep;
        baseline = heap();
    }

    /// <summary>How many collections were asked for.</summary>
    public int Collections { get; private set; }

    /// <summary>Before a tile: true when this call asked for a collection (and waited for it a little).</summary>
    public bool Check()
    {
        if (budget <= 0) return false;
        lock (gate)
        {
            if (last is { } before && now() - before < gap) return false;
            if (heap() - baseline <= budget) return false;
        }
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return false;
        try
        {
            lock (gate)
            {
                // Another builder may have just done it.
                if (last is { } before && now() - before < gap) return false;
                last = now();
                Collections++;
            }
            var count = finished();
            collect();
            for (var waited = 0; waited < WaitMs && finished() == count; waited += PollMs) sleep(PollMs);
            // Only what a finished collection left is live; a heap read while it still runs is mostly garbage.
            if (finished() != count)
            {
                var after = settled();
                lock (gate)
                    if (after - baseline > budget) baseline = after;
            }
            return true;
        }
        finally
        {
            Volatile.Write(ref busy, 0);
        }
    }
}

/// <summary>
/// A value that is acted on only once it has changed and then held for <c>settle</c>: a collider that keeps switching
/// on and off never sets off a re-read, a real change does, once.
/// </summary>
public sealed class SteadyChange(TimeSpan settle)
{
    private ulong? accepted;
    private ulong seen;
    private TimeSpan since;

    /// <summary>The value seen now; true when a change has held long enough to act on (it is then taken as the value).</summary>
    public bool Observe(ulong value, TimeSpan now)
    {
        if (accepted == null)
        {
            Reset(value);
            return false;
        }
        if (value == accepted)
        {
            seen = value;
            return false;
        }
        if (value != seen)
        {
            seen = value;
            since = now;
            return false;
        }
        if (now - since < settle) return false;
        accepted = value;
        return true;
    }

    /// <summary>Takes a value as the current one without acting (a new zone was read).</summary>
    public void Reset(ulong value)
    {
        accepted = value;
        seen = value;
    }
}
