using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.SavedPlaces;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Logic;

internal enum CraftPlaceAction { Wait, Craft, Hold }

/// <summary>One crafting place for the whole log batch. Losing it must never enable a fallback.</summary>
internal sealed class LogCraftPlace
{
    private readonly SavedPlace? chosen;
    private readonly (bool HasPoint, float X, float Y, float Z, float Radius) point;
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(3);
    private DateTime? unknownSince;
    private DateTime lastReading;
    private DateTime? unresolvedBy;
    private bool confirmed;

    public void SkipReading() => unknownSince = null;
    public void Reset()
    {
        confirmed = false;
        unknownSince = unresolvedBy = null;
    }

    // Only a batch already crafting at a confirmed spot may ride out a brief map refresh.
    public CraftPlaceAction Check(bool? atPlace, DateTime now, DateTime? searchDeadline = null, bool starting = false)
    {
        if (atPlace is { } known)
        {
            Reset();
            confirmed = known;
            return known ? CraftPlaceAction.Craft : CraftPlaceAction.Hold;
        }
        if (now - lastReading > Grace) SkipReading();
        lastReading = now;
        // Loading, search restarts and skipped readings share one deadline.
        unresolvedBy = YardSpot.CheckDeadline(now, unresolvedBy, searchDeadline);
        unknownSince ??= now;
        if (now >= unresolvedBy) return CraftPlaceAction.Hold;
        return starting || !confirmed || now - unknownSince >= Grace ? CraftPlaceAction.Wait : CraftPlaceAction.Craft;
    }

    public string HoldReason(bool removed, bool missedPin, string? failure, bool arrived = false)
    {
        if (removed) return L("The crafting place is no longer available. Check Craft here on the Places page, then resume.");
        if (missedPin || arrived && failure == null && unresolvedBy == null)
            return L("Couldn't stand on the Craft here spot. Move the pin to open floor, then resume.");
        if (failure != null) return failure;
        if (unresolvedBy != null) return YardSpot.CouldNotCheck;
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
        previous?.Reset();
        if (!strictPlace) return null;
        // A paused run must still have a destination after its last ticked place is removed.
        if (previous?.Current(places) != null || !places.Any(p => p.CraftHere)) return previous;
        return new(choose());
    }

    public SavedPlace? Current(IReadOnlyCollection<SavedPlace> places)
        => chosen is { CraftHere: true, Id: > 0 } p && places.Contains(p)
            && point == PointOf(p) ? p : null;
}
