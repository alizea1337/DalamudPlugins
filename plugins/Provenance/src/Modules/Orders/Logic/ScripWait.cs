using System;

namespace Provenance.Modules.Orders.Logic;

/// <summary>
/// When a scrip round with only closed timed nodes left should turn in what it has gathered instead of standing beside
/// the node: the scrips at hand and those in the bags buy something now, and the wait is long enough for the trip to the
/// appraiser and the exchange. The next round earns the rest.
/// </summary>
internal static class ScripWait
{
    /// <param name="decision">The scheduler's decision this tick.</param>
    /// <param name="workNow">A worker is busy or has work it can do now (a node open, a fish biting).</param>
    /// <param name="lead">How early the run sets off for a timed node.</param>
    /// <param name="earned">What the round's collectables in the bags pay.</param>
    /// <param name="have">Scrips the character has.</param>
    /// <param name="cheapestUnbought">The cheapest thing the order still buys with these scrips (0: nothing).</param>
    public static bool TurnInEarly(GatherDecision decision, bool workNow, TimeSpan lead, int earned, int have, int cheapestUnbought)
        => decision.Mode == GatherMode.Wait && !workNow
           && decision.NextWindow is { } wait && wait != TimeSpan.MaxValue && wait > lead + HostedWait.HandBackMargin
           && earned > 0 && cheapestUnbought > 0 && (long)have + earned >= cheapestUnbought;
}
