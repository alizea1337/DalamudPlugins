using System;
using System.Numerics;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.SavedPlaces;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Logic;

internal enum WaitAction { Gather, LocalCrystal, ChoosePlace, ContinueTrip, Stand }

internal readonly record struct LogWindowTrip(TimeSpan Outbound, TimeSpan? Return, bool TravelAhead = true)
{
    // Standing in the gathering zone now doesn't mean we can teleport back to it after leaving.
    public static TimeSpan? BackFrom(SavedPlace place, uint territory, Vector2 node, Func<Trip?> teleport)
    {
        var route = place.Kind == PlaceKind.Spot && place.HasPoint && !place.InHousingWard && place.Territory == territory
            ? new Trip(WalkYalms: Vector2.Distance(new(place.X, place.Z), node))
            : teleport();
        return route is { } trip ? TimeSpan.FromSeconds(TripTime.Seconds(trip)) : null;
    }

    /// <summary>The way back to a fish, on top of the lead for timed nodes: the longer of the route and the trip the fisher allows for, then its preparation.</summary>
    public static TimeSpan? FishReturn(TimeSpan? route, TimeSpan prep, TimeSpan windowLead)
    {
        if (route is not { } way) return null;
        var before = prep + (way > SpotChoice.Trip ? way : SpotChoice.Trip) - windowLead;
        return before > TimeSpan.Zero ? before : TimeSpan.Zero;
    }
}

/// <summary>Both kinds of long wait share the same trip and retry budget until gathering resumes.</summary>
internal sealed class GatheringWait
{
    private static readonly TimeSpan RoundTrip = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan SavedPlaceTrip = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MinimumAtPlace = TimeSpan.FromMinutes(2);
    private int failures;
    private DateTimeOffset retryAt;
    public string Status { get; private set; } = "";

    // Keep the reservation through arrival, crafting and the handover to the gathering worker.
    private DateTimeOffset opens;
    private TimeSpan back;
    public TimeSpan Lead(DateTimeOffset now, TimeSpan configured) => now < opens ? configured + back : configured;
    public bool ReturnDue(DateTimeOffset now, TimeSpan configured) => now < opens && opens - now <= configured + back;

    public WaitAction Next(GatherDecision decision, bool work, bool travelling, DateTimeOffset now, TimeSpan lead, bool hosted,
        LogWindowTrip? requiredTrip = null, bool atPlace = false)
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
            // Left empty: no reason to add to the headline, which names what is waited for and when it opens.
            Status = "";
            return WaitAction.Stand;
        }
        if (travelling) return WaitAction.ContinueTrip;
        var beforeDeparture = decision.NextWindow - lead;
        if (requiredTrip is { } trip)
        {
            if (!trip.TravelAhead)
            {
                Status = L("Travelling to timed nodes before they open is turned off.");
                return WaitAction.Stand;
            }
            if (trip.Return is not { } journey)
            {
                Status = L("Couldn't confirm a route back from the saved crafting place.");
                return WaitAction.Stand;
            }
            if (beforeDeparture is not { } gap || (atPlace
                ? gap - journey < MinimumAtPlace
                : gap < SavedPlaceTrip || gap <= journey + trip.Outbound))
            {
                Status = atPlace
                    ? L("There isn't time to craft before heading back.")
                    : L("There isn't time to get to the saved crafting place and back.");
                return WaitAction.Stand;
            }
            opens = now + gap + lead;
            back = journey;
            return WaitAction.ChoosePlace;
        }
        if (beforeDeparture < RoundTrip)
        {
            Status = L("The wait is too short to go somewhere safe and return before departure.");
            return WaitAction.Stand;
        }
        return beforeDeparture < SavedPlaceTrip ? WaitAction.LocalCrystal : WaitAction.ChoosePlace;
    }

    public static (SavedPlace? Place, string? StandReason) Destination(WaitAction action, bool safeHere,
        Func<SavedPlace?> craftingPlace, Func<SavedPlace?> localCrystal, Func<SavedPlace?> fallback,
        SavedPlace? requiredPlace = null)
    {
        if (requiredPlace != null) return (safeHere ? null : requiredPlace, null);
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
