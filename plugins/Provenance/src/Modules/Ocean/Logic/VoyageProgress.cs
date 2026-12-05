using System;

namespace Provenance.Modules.Ocean.Logic;

public enum VoyageState { BeforeBoarding, AtSea, ChangingArea, Completed, DifferentDuty, Left, Expired }

/// <summary>One registration and one voyage. A temporary loss of the director between areas must never register again.</summary>
public sealed class VoyageProgress
{
    internal DateTimeOffset Deadline { get; }
    internal uint RouteId { get; private set; }
    private bool awaitingShip;
    private DateTimeOffset? lastAbsentFrame;
    private TimeSpan loadedAbsence;

    public VoyageProgress(DateTimeOffset start, DateTimeOffset registration, int maxMinutes, uint routeId = 0)
    {
        RouteId = routeId;
        // Allow the whole fifteen-minute registration window and all three stops, including loading and results.
        var endOfVoyage = (registration > start ? registration : start).AddMinutes(60);
        Deadline = maxMinutes > 0 && start.AddMinutes(maxMinutes) < endOfVoyage
            ? start.AddMinutes(maxMinutes) : endOfVoyage;
    }

    internal bool AcceptsRoute(uint observed)
    {
        if (observed == 0) return true;
        // A run joined aboard may begin before the director has announced its route.
        if (RouteId == 0) RouteId = observed;
        return observed == RouteId;
    }

    public static bool CanWait(DateTimeOffset start, DateTimeOffset registration, int maxMinutes)
        // The duty can fill at the end of registration. Reserve the queue window plus 30 minutes at sea.
        => registration.AddMinutes(45) <= start.AddMinutes(maxMinutes > 0 ? maxMinutes : 24 * 60);

    public VoyageState Observe(DateTimeOffset now, bool onShip, bool finished, bool enteringDuty = false,
        bool loading = false, uint expectedDuty = 0, uint liveDuty = 0)
    {
        awaitingShip |= enteringDuty || onShip;
        if (!loading)
        {
            if (enteringDuty && expectedDuty != 0 && liveDuty != 0 && expectedDuty != liveDuty) return VoyageState.DifferentDuty;
            if (onShip && finished) return VoyageState.Completed;
        }
        if (now >= Deadline) return VoyageState.Expired;
        if (loading)
        {
            lastAbsentFrame = null;
            return VoyageState.ChangingArea;
        }
        if (onShip)
        {
            lastAbsentFrame = null;
            loadedAbsence = TimeSpan.Zero;
            return VoyageState.AtSea;
        }
        if (!awaitingShip) return VoyageState.BeforeBoarding;
        if (lastAbsentFrame is { } previous && now > previous) loadedAbsence += now - previous;
        lastAbsentFrame = now;
        return loadedAbsence < TimeSpan.FromSeconds(30) ? VoyageState.ChangingArea : VoyageState.Left;
    }
}
