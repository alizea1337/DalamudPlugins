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
        if (place != null) point = (place.HasPoint, place.X, place.Y, place.Z, place.Radius);
    }

    // No rule means the normal order behaviour. A rule with no reachable place pauses the batch.
    public static LogCraftPlace? ForBatch(bool logBatch, IReadOnlyCollection<SavedPlace> places, Func<SavedPlace?> choose)
        => logBatch && places.Any(p => p.CraftHere) ? new(choose()) : null;

    public SavedPlace? Current(IReadOnlyCollection<SavedPlace> places)
        => chosen is { CraftHere: true, Id: > 0 } p && places.Contains(p)
            && point == (p.HasPoint, p.X, p.Y, p.Z, p.Radius) ? p : null;
}
