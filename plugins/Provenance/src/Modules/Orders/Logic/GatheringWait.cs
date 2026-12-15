using System;
using Provenance.Core.Logic.SavedPlaces;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Logic;

internal enum WaitAction { Gather, LocalCrystal, ChoosePlace, ContinueTrip, Stand }

/// <summary>Both kinds of long wait share the same trip and retry budget until gathering resumes.</summary>
internal sealed class GatheringWait
{
    private static readonly TimeSpan RoundTrip = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan SavedPlaceTrip = TimeSpan.FromMinutes(10);
    private int failures;
    private DateTimeOffset retryAt;
    public string Status { get; private set; } = "";

    public WaitAction Next(GatherDecision decision, bool work, bool travelling, DateTimeOffset now, TimeSpan lead, bool hosted,
        double? requiredTripSeconds = null)
    {
        // The order has already secured the handover. Open nodes can wait until the batch finishes.
        if (decision.Mode == GatherMode.CraftForSpace)
            return travelling ? WaitAction.ContinueTrip : WaitAction.ChoosePlace;
        if (decision.Mode == GatherMode.Gather || work)
        {
            Reset();
            return WaitAction.Gather;
        }
        if (failures >= 2 || now < retryAt) return WaitAction.Stand;
        if (hosted && decision.Mode == GatherMode.Wait)
        {
            Status = L("Waiting here with the expedition.");
            return WaitAction.Stand;
        }
        if (travelling) return WaitAction.ContinueTrip;
        var beforeDeparture = decision.NextWindow - lead;
        if (requiredTripSeconds is { } trip && (beforeDeparture is not { } gap || gap < SavedPlaceTrip || gap.TotalSeconds <= 2 * trip))
        {
            Status = L("Waiting for the next gathering window. There isn't time to get to the saved crafting place and back.");
            return WaitAction.Stand;
        }
        if (beforeDeparture < RoundTrip)
        {
            Status = L("The wait is too short to go somewhere safe and return before departure.");
            return WaitAction.Stand;
        }
        return beforeDeparture < SavedPlaceTrip ? WaitAction.LocalCrystal : WaitAction.ChoosePlace;
    }

    public static (SavedPlace? Place, string? StandReason) Destination(WaitAction action, bool safeHere,
        Func<SavedPlace?> craftingPlace, Func<SavedPlace?> localCrystal, Func<SavedPlace?> fallback)
    {
        if (action == WaitAction.ChoosePlace && craftingPlace() is { } preferred) return (preferred, null);
        if (safeHere) return (null, null);
        if (localCrystal() is { } nearby) return (nearby, null);
        return action == WaitAction.LocalCrystal ? (null, L("No aetheryte in this zone to wait at.")) : (fallback(), null);
    }

    public void Failed(DateTimeOffset now, string reason)
    {
        failures++;
        retryAt = now.AddMinutes(1);
        Status = failures == 1 ? L($"{reason} Waiting here for a minute before trying again.") : L($"{reason} Waiting here until departure.");
    }

    public void Reset()
    {
        failures = 0;
        retryAt = default;
        Status = "";
    }
}
