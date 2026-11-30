using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Nav.Maps;

internal readonly record struct PlotGateSource(bool Global, ulong MapKey, string Path);

/// <summary>Only plots represented by a temporary fixed barrier need another look. The next full layout read replaces this set.</summary>
internal sealed class LoadingPlotGates
{
    private const int PerPass = 4;
    private readonly List<PlotGateSource> loading = new();
    private int next;

    public bool Empty => loading.Count == 0;

    public void Watch(PlotGateSource source, LayoutGates.PlotPlacement placement)
    {
        if (placement.Block.HasValue) loading.Add(source);
    }

    public bool AnyReady(Func<PlotGateSource, bool> ready)
    {
        var count = Math.Min(PerPass, loading.Count);
        for (var i = 0; i < count; i++)
        {
            var gate = loading[next];
            next = (next + 1) % loading.Count;
            if (ready(gate)) return true;
        }
        return false;
    }
}
