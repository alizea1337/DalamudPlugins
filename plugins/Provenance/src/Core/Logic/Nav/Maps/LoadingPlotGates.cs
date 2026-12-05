using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Maps;

internal readonly record struct PlotGateSource(bool Global, ulong MapKey, string Path)
{
    // In a readable table a missing row has no active flag. A present row can still be loading its path.
    internal GateLookup Identify(bool tableReady, bool? active, string? path)
    {
        if (!tableReady) return GateLookup.Unreadable;
        if (active != true) return GateLookup.Changed;
        if (string.IsNullOrEmpty(path)) return GateLookup.Unreadable;
        return string.Equals(Path, path, StringComparison.OrdinalIgnoreCase) ? GateLookup.Unplaced : GateLookup.Changed;
    }
}

internal enum GateLookup { Unreadable, Unplaced, Placed, Changed }

/// <summary>Retry budgets for unlocated and closed plot gates on the current ward visit.</summary>
internal sealed class WardGateReads
{
    private const int SpeculativeLimit = 10;
    private TimeSpan? missingSince;
    private TimeSpan nextRetry, nextProbe;
    private ulong? hash;
    private bool hashChanged;
    private int attempts, nextSource;

    public YardVisit? Visit { get; private set; }
    public LoadingPlotGates LoadingPlots { get; private set; } = new();
    public IReadOnlyList<PlotGateSource> Unresolved { get; private set; } = [];
    public bool WatchHash => missingSince != null && attempts < SpeculativeLimit;

    public bool Enter(YardVisit current)
    {
        if (Visit == current) return false;
        Visit = current;
        LoadingPlots = new();
        attempts = 0;
        Mapped();
        return true;
    }

    public void Missing(TimeSpan now, params PlotGateSource[] sources)
    {
        if (missingSince == null)
        {
            missingSince = now;
            nextRetry = now + TimeSpan.FromSeconds(45); // 15 s loading, then 30 s unavailable.
        }
        Unresolved = sources;
        nextSource = 0;
    }

    public void LayoutGap()
    {
        hash = null;
        hashChanged = false;
    }

    public void Mapped()
    {
        missingSince = null;
        Unresolved = [];
        LayoutGap();
    }

    public void ObserveHash(ulong current)
    {
        hashChanged |= hash.HasValue && hash != current;
        hash = current;
    }

    public bool CanRead(TimeSpan now) => missingSince == null || now - missingSince < TimeSpan.FromSeconds(15);

    // Called only while routing is blocked. A positive probe permits one full read; only that read can publish a map.
    public bool Retry(TimeSpan now, Func<PlotGateSource, GateLookup> probe)
    {
        if (attempts < SpeculativeLimit)
        {
            if (!hashChanged && now < nextRetry) return false;
            attempts++;
            hashChanged = false;
            nextRetry = now + TimeSpan.FromSeconds(30);
            nextProbe = now + TimeSpan.FromSeconds(5);
            return true;
        }
        if (Unresolved.Count == 0 || now < nextProbe) return false;
        nextProbe = now + TimeSpan.FromSeconds(5);
        var source = Unresolved[nextSource];
        nextSource = (nextSource + 1) % Unresolved.Count;
        return probe(source) is GateLookup.Placed or GateLookup.Changed;
    }
}

/// <summary>Only fixed, closed barriers are polled. Refreshes retain each surviving gate's first observation.</summary>
internal sealed class LoadingPlotGates
{
    private sealed class Gate(Vector3 centre)
    {
        public Vector3 Centre = centre;
        public TimeSpan Since;
        public bool Near, ApproachPending, Logged;
    }

    private const int PerPass = 4;
    private readonly List<PlotGateSource> order = [];
    private readonly Dictionary<PlotGateSource, Gate> gates = [];
    private int next;
    public bool Empty => order.Count == 0;

    public void Watch(PlotGateSource source, LayoutGates.PlotPlacement placement)
    {
        if (placement.Block is { } block && gates.TryAdd(source, new Gate(block.Translation))) order.Add(source);
    }

    public void Refresh(LoadingPlotGates snapshot, TimeSpan now)
    {
        foreach (var source in order)
            if (!snapshot.gates.ContainsKey(source)) gates.Remove(source);
        order.Clear();
        foreach (var source in snapshot.order)
        {
            order.Add(source);
            var centre = snapshot.gates[source].Centre;
            if (gates.TryGetValue(source, out var gate)) gate.Centre = centre;
            else gates.Add(source, new Gate(centre) { Since = now });
        }
        next = 0;
    }

    public bool AnyReady(Func<PlotGateSource, bool> ready, TimeSpan now, Vector3 position, Action<PlotGateSource> expired)
    {
        // A short approach can fall entirely between this gate's turns to read the layout.
        foreach (var source in order)
        {
            var gate = gates[source];
            var distance = Vector3.DistanceSquared(gate.Centre, position);
            if (!gate.Near && distance < 20 * 20)
            {
                gate.Near = true;
                gate.ApproachPending = true;
            }
            else if (distance > 30 * 30) gate.Near = false;
            if (!gate.Logged && now - gate.Since >= TimeSpan.FromSeconds(30))
            {
                expired(source);
                gate.Logged = true;
            }
        }

        var budget = PerPass;
        for (var i = 0; i < order.Count && budget > 0; i++)
        {
            var source = order[next];
            next = (next + 1) % order.Count;
            var gate = gates[source];
            if (gate.Logged && !gate.ApproachPending) continue;
            budget--;
            gate.ApproachPending = false;
            if (ready(source)) return true;
        }
        return false;
    }
}
