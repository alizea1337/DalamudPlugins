using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Logic.Run;

internal enum LandingStep { Press, RouteToStand, RouteToFloor, Fail }

/// <summary>One approach to a gathering node or fishing stand. The navigator handles its own refused landings.</summary>
internal struct WorkerLanding
{
    private int presses;
    private bool routed;
    private bool triedFloor;

    public bool CanTryFloor(bool inFlight, NavFailure? failure)
        => inFlight && routed && !triedFloor && (failure == null
            || failure is { ByPlayer: false, SteeringRequest: null, Retryable: false }
                && (failure.MapAnswer || failure.LandingRefused || failure.NoHeadway));

    // A landing detour can temporarily take the node out of sight.
    public bool WaitForRoute(bool busy) => routed && busy;

    /// <summary>Called while mounted and the navigator is idle. A cordial alone never warrants another trip.</summary>
    public LandingStep Next(bool inFlight, bool high = false, bool forCordial = false, bool floorAvailable = false)
    {
        if (!inFlight) return ++presses <= 8 ? LandingStep.Press : LandingStep.Fail;
        if (routed)
        {
            if (triedFloor || !floorAvailable || forCordial) return LandingStep.Fail;
            triedFloor = true;
            return LandingStep.RouteToFloor;
        }
        if ((!high || forCordial) && presses < 2)
        {
            presses++;
            return LandingStep.Press;
        }
        if (forCordial) return LandingStep.Fail;
        routed = true;
        presses = 0;
        return LandingStep.RouteToStand;
    }
}
