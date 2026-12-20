using System;

namespace Provenance.Modules.Orders.Logic;

internal enum ScripBagStep { Wait, Ready, Stop }

/// <summary>Check before the free-slot stop, including the last tick of an errand.</summary>
internal sealed class ScripBagWait
{
    private DateTime? since;

    public void Reset() => since = null;

    public (ScripBagStep Step, int Free) Read(DateTime now, bool ready, Func<int> freeSlots)
    {
        since ??= now;
        var step = ScripWait.Bags(ready, now - since.Value);
        if (step != ScripBagStep.Ready) return (step, 0);
        Reset();
        return (step, freeSlots());
    }
}

/// <summary>
/// When a scrip round with only closed timed nodes left should turn in what it has gathered instead of standing beside
/// the node: the scrips at hand and those in the bags buy something now, and the wait is long enough for the trip to the
/// appraiser and the exchange. The next round earns the rest.
/// </summary>
internal static class ScripWait
{
    /// <summary>A loading bag is neither empty nor full. Only count it once all four bags are available.</summary>
    public static ScripBagStep Bags(bool ready, TimeSpan elapsed) => ready ? ScripBagStep.Ready
        : elapsed >= TimeSpan.FromSeconds(10) ? ScripBagStep.Stop : ScripBagStep.Wait;

    /// <summary>Nothing to do but wait, for longer than the lead and a trip to the appraiser: asked first, as it costs nothing.</summary>
    /// <param name="decision">The scheduler's decision this tick.</param>
    /// <param name="workNow">A worker is busy or has work it can do now (a node open, a fish biting).</param>
    /// <param name="lead">How early the run sets off for a timed node.</param>
    public static bool LongWait(GatherDecision decision, bool workNow, TimeSpan lead)
        => decision.Mode == GatherMode.Wait && !workNow
           && decision.NextWindow is { } wait && wait != TimeSpan.MaxValue && wait > lead + HostedWait.HandBackMargin;

    /// <inheritdoc cref="LongWait"/>
    /// <param name="earned">What the round's collectables in the bags pay.</param>
    /// <param name="have">Scrips the character has.</param>
    /// <param name="cheapestUnbought">The cheapest thing the order still buys with these scrips (0: nothing).</param>
    public static bool TurnInEarly(GatherDecision decision, bool workNow, TimeSpan lead, int earned, int have, int cheapestUnbought)
        => LongWait(decision, workNow, lead) && earned > 0 && cheapestUnbought > 0 && (long)have + earned >= cheapestUnbought;
}
