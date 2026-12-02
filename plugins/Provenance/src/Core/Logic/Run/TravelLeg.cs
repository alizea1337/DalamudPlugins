using System.Numerics;

namespace Provenance.Core.Logic.Run;

/// <summary>A navigation request and, for a fixed map marker, the ground it was sent to.</summary>
public readonly record struct TravelLeg(ulong? Request, Vector3? FixedGround)
{
    // The ground joined to the character can change after takeoff. Keep the chosen floor for this trip
    // and sample again after it ends, is replaced, or has to recover.
    public Vector3? GroundFor(ulong? activeRequest)
        => Request.HasValue && Request == activeRequest ? FixedGround : null;

    public static bool MayTakeOff(bool navigatorCanMount, bool mounted, bool flightUnlocked)
        => flightUnlocked && (mounted || navigatorCanMount);
}
