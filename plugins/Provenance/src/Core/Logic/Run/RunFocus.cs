using System.Collections.Generic;

namespace Provenance.Core.Logic.Run;

/// <summary>What the Run page shows.</summary>
public enum RunShows
{
    /// <summary>The order run: under way, its result, or an interrupted run to review.</summary>
    Order,

    /// <summary>Another module's activity under way (an expedition, a delivery round), from its compact view.</summary>
    Activity,

    /// <summary>Nothing under way: the order run's preview, with how to start.</summary>
    Preview,
}

/// <param name="View">The compact view shown, as an index into the modules' views; -1 for none.</param>
public readonly record struct RunFocus(RunShows Shows, int View)
{
    /// <summary>
    /// What the Run page shows. In this order: the order run while it is under way (<paramref name="orderBusy"/>: going,
    /// pausing, paused or stopping); else another module's activity under way, the last added first, as the compact
    /// window asks; else the order run while it still has something to show (<paramref name="orderShowing"/>: a result or
    /// a run to review); else the preview. A view that is only set up or ran last never takes the page: the preview is
    /// where an order run starts.
    /// </summary>
    /// <param name="orderView">The order run's own view among <paramref name="claims"/>, never counted as another activity.</param>
    public static RunFocus Pick(IReadOnlyList<CompactClaim> claims, int orderView, bool orderBusy, bool orderShowing)
    {
        if (orderBusy) return new(RunShows.Order, orderView);
        for (var i = claims.Count - 1; i >= 0; i--)
            if (i != orderView && claims[i].Active) return new(RunShows.Activity, i);
        return orderShowing ? new(RunShows.Order, orderView) : new(RunShows.Preview, -1);
    }
}
