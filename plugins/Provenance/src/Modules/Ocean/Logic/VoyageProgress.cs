using System;

namespace Provenance.Modules.Ocean.Logic;

public enum VoyageState { BeforeBoarding, AtSea, ChangingArea, Completed, Left, Expired }

/// <summary>One registration and one voyage. A temporary loss of the director between areas must never register again.</summary>
public sealed class VoyageProgress
{
    private readonly DateTimeOffset deadline;
    private bool sawShip;
    private DateTimeOffset? lostShip;

    public VoyageProgress(DateTimeOffset start, DateTimeOffset registration, int maxMinutes)
    {
        // Allow the whole fifteen-minute registration window and all three stops, including loading and results.
        var endOfVoyage = (registration > start ? registration : start).AddMinutes(60);
        deadline = maxMinutes > 0 && start.AddMinutes(maxMinutes) < endOfVoyage
            ? start.AddMinutes(maxMinutes) : endOfVoyage;
    }

    public static bool CanWait(DateTimeOffset start, DateTimeOffset registration, int maxMinutes)
        => maxMinutes <= 0 || registration < start.AddMinutes(maxMinutes);

    public VoyageState Observe(DateTimeOffset now, bool onShip, bool finished)
    {
        if (onShip && finished) return VoyageState.Completed;
        if (now >= deadline) return VoyageState.Expired;
        if (onShip)
        {
            sawShip = true;
            lostShip = null;
            return VoyageState.AtSea;
        }
        if (!sawShip) return VoyageState.BeforeBoarding;
        lostShip ??= now;
        return now - lostShip.Value < TimeSpan.FromSeconds(30) ? VoyageState.ChangingArea : VoyageState.Left;
    }
}
