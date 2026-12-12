namespace Provenance.Core.Logic.Run;

internal enum LandingStep { Press, RouteToStand, Fail }

/// <summary>One approach to a gathering node or fishing stand. The navigator handles its own refused landings.</summary>
internal struct WorkerLanding
{
    private int presses;
    private bool routed;

    // A landing detour can temporarily take the node out of sight.
    public bool WaitForRoute(bool busy) => routed && busy;

    /// <summary>Called while mounted and the navigator is idle. A cordial alone never warrants another trip.</summary>
    public LandingStep Next(bool inFlight, bool high = false, bool forCordial = false)
    {
        if (!inFlight) return ++presses <= 8 ? LandingStep.Press : LandingStep.Fail;
        if (routed) return LandingStep.Fail;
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
