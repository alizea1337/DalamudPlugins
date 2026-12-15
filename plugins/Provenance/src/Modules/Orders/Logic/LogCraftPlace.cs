using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.SavedPlaces;

namespace Provenance.Modules.Orders.Logic;

/// <summary>One crafting place for the whole log batch. Losing it must never enable a fallback.</summary>
internal sealed class LogCraftPlace
{
    private readonly SavedPlace? chosen;
    private readonly (bool HasPoint, float X, float Y, float Z, float Radius) point;

    private LogCraftPlace(SavedPlace? place)
    {
        chosen = place;
        if (place != null) point = PointOf(place);
    }

    private static (bool, float, float, float, float) PointOf(SavedPlace p) => (p.HasPoint, p.X, p.Y, p.Z, p.Radius);

    // No rule means the normal order behaviour. A rule with no reachable place pauses the batch.
    public static LogCraftPlace? ForBatch(bool logBatch, IReadOnlyCollection<SavedPlace> places, Func<SavedPlace?> choose,
        LogCraftPlace? previous = null)
    {
        if (!logBatch) return null;
        // A paused run must still have a destination after its last ticked place is removed.
        if (previous?.Current(places) != null || !places.Any(p => p.CraftHere)) return previous;
        return new(choose());
    }

    public SavedPlace? Current(IReadOnlyCollection<SavedPlace> places)
        => chosen is { CraftHere: true, Id: > 0 } p && places.Contains(p)
            && point == PointOf(p) ? p : null;
}
