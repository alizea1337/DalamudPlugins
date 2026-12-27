using System;

namespace Provenance.Modules.Orders.Logic;

/// <summary>
/// When a run working for an expedition (a batch of crafting-log entries) should end and hand the character back
/// instead of standing beside a closed timed node: the expedition works on other entries meanwhile and comes back
/// before the node opens.
/// </summary>
internal static class HostedWait
{
    /// <summary>
    /// The wait beyond the lead that makes handing back worth it. The expedition comes back earlier than this before
    /// the opening (its own allowance is smaller), so a run started for a due window never hands back again.
    /// </summary>
    public static readonly TimeSpan HandBackMargin = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The detail of a run that stands and waits for a reason. An expedition shows it in place of the headline, so there what is
    /// waited for and how long comes first.
    /// </summary>
    public static string Detail(bool hosted, string headline, string reason)
        => hosted && reason.Length > 0 ? $"{headline}. {reason}" : reason;

    /// <param name="decision">The scheduler's decision this tick.</param>
    /// <param name="workNow">A worker is busy or has work it can do now (a node open, a fish biting).</param>
    /// <param name="lead">How early the run sets off for a timed node.</param>
    /// <param name="standing">The run has parts to craft but would only stand there: no time for the trip to its crafting place, or no way to it.</param>
    public static bool ShouldHandBack(GatherDecision decision, bool workNow, TimeSpan lead, bool standing = false)
        => (decision.Mode == GatherMode.Wait || standing && decision.Mode == GatherMode.CraftMeanwhile) && !workNow
           && decision.NextWindow is { } wait && wait != TimeSpan.MaxValue && wait > lead + HandBackMargin;
}
