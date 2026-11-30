using System;

namespace Provenance.Modules.Ocean.Logic;

public enum VoyageState { BeforeBoarding, AtSea, ChangingArea, Completed, Left, Expired }

/// <summary>One registration and one voyage. A temporary loss of the director between areas must never register again.</summary>
public sealed class VoyageProgress
{
    internal DateTimeOffset Deadline { get; }
    internal uint RouteId { get; private set; }
    private bool sawShip;
    private DateTimeOffset? lostShip;

    public VoyageProgress(DateTimeOffset start, DateTimeOffset registration, int maxMinutes, uint routeId = 0)
    {
        RouteId = routeId;
        // Allow the whole fifteen-minute registration window and all three stops, including loading and results.
        var endOfVoyage = (registration > start ? registration : start).AddMinutes(60);
        Deadline = maxMinutes > 0 && start.AddMinutes(maxMinutes) < endOfVoyage
            ? start.AddMinutes(maxMinutes) : endOfVoyage;
    }

    internal bool AcceptsRoute(uint observed, bool forGuide)
    {
        if (observed == 0) return true;
        // A Fish Guide run joined aboard may begin before the director has announced its route.
        if (forGuide && RouteId == 0) RouteId = observed;
        return RouteId == 0 || observed == RouteId;
    }

    public static bool CanWait(DateTimeOffset start, DateTimeOffset registration, int maxMinutes)
        // The duty can fill at the end of registration. Reserve the queue window plus 30 minutes at sea.
        => registration.AddMinutes(45) <= start.AddMinutes(maxMinutes > 0 ? maxMinutes : 24 * 60);

    public VoyageState Observe(DateTimeOffset now, bool onShip, bool finished, bool enteringDuty = false)
    {
        if (onShip && finished) return VoyageState.Completed;
        if (now >= Deadline) return VoyageState.Expired;
        if (onShip)
        {
            sawShip = true;
            lostShip = null;
            return VoyageState.AtSea;
        }
        if (!sawShip && !enteringDuty && lostShip == null) return VoyageState.BeforeBoarding;
        lostShip ??= now;
        return now - lostShip.Value < TimeSpan.FromSeconds(30) ? VoyageState.ChangingArea : VoyageState.Left;
    }
}
