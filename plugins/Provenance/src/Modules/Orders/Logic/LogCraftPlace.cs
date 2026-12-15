using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.SavedPlaces;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Logic;

/// <summary>One crafting place for the whole log batch. Losing it must never enable a fallback.</summary>
internal sealed class LogCraftPlace
{
    private readonly SavedPlace? chosen;
    private readonly (bool HasPoint, float X, float Y, float Z, float Radius) point;
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(3);
    private DateTime? unknownSince;
    private DateTime lastReading;

    private DateTime? firstSearchDeadline;

    public void SkipReading() => unknownSince = firstSearchDeadline = null;

    // Only after arrival. A yard rebuild invalidates the floor search for a few frames.
    public bool CanContinue(bool? atPlace, DateTime now, DateTime? searchDeadline = null)
    {
        if (atPlace is { } known)
        {
            SkipReading();
            return known;
        }
        if (now - lastReading > Grace) SkipReading();
        lastReading = now;
        // Map loading before the first search costs none of its budget. Revisions cannot renew it.
        firstSearchDeadline ??= searchDeadline;
        if (now >= firstSearchDeadline) return false;
        if (searchDeadline != null)
        {
            unknownSince = null;
            return now < searchDeadline;
        }
        unknownSince ??= now;
        return now - unknownSince.Value < Grace;
    }

    public string HoldReason(bool removed, bool missedPin, string? failure)
    {
        if (removed) return L("The crafting place is no longer available. Check Craft here on the Places page, then resume.");
        if (failure == null && (unknownSince != null || firstSearchDeadline != null))
            return L("Couldn't check the spot at the house. Check the spot before resuming.");
        if (missedPin) return L("Couldn't stand on the Craft here spot. Move the pin to open floor, then resume.");
        if (failure != null) return failure;
        return L("You left the crafting spot. Return to it, then resume.");
    }

    private LogCraftPlace(SavedPlace? place)
    {
        chosen = place;
        if (place != null) point = PointOf(place);
    }

    private static (bool, float, float, float, float) PointOf(SavedPlace p) => (p.HasPoint, p.X, p.Y, p.Z, p.Radius);

    // A planned batch keeps its bag snapshot even if only one recipe remains.
    public static bool UseSingle(bool batchRequested, LogCraftPlace? required)
        => !batchRequested && required == null;

    // No rule means the normal order behaviour. A rule with no reachable place pauses the batch.
    public static LogCraftPlace? ForBatch(bool strictPlace, IReadOnlyCollection<SavedPlace> places, Func<SavedPlace?> choose,
        LogCraftPlace? previous = null)
    {
        previous?.SkipReading();
        if (!strictPlace) return null;
        // A paused run must still have a destination after its last ticked place is removed.
        if (previous?.Current(places) != null || !places.Any(p => p.CraftHere)) return previous;
        return new(choose());
    }

    public SavedPlace? Current(IReadOnlyCollection<SavedPlace> places)
        => chosen is { CraftHere: true, Id: > 0 } p && places.Contains(p)
            && point == PointOf(p) ? p : null;
}
