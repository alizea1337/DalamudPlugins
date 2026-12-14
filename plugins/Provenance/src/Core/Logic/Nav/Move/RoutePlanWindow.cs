using System;
using Provenance.Core.Logic.Nav.Maps;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

internal enum RoutePlanStep { Wait, Plan, MapExpired, TimedOut, Unavailable }
internal enum MapQueryAction { Publish, Retry, Expire }

/// <summary>One deadline for coverage, queries and any repeat search against changed geometry.</summary>
internal record struct RoutePlanWindow
{
    private const double MapWait = 20;
    private readonly double planUntil;
    private double? WaitUntil { get; set; }
    private bool VerifyOnly { get; init; }
    internal string? MapRetryReason { get; private set; }
    // A worker can still be waiting for tiles after its previous route has ended.
    internal string? QueryMapReason { get; set; }

    public RoutePlanWindow(double now, double? mapWaitSeconds = null)
    {
        WaitUntil = now + Math.Clamp(mapWaitSeconds ?? MapWait, 0, MapWait);
        planUntil = now + NavTripMaps.Budget.TotalSeconds;
    }

    public TimeSpan Remaining(double now) => TimeSpan.FromSeconds(Math.Max(0, planUntil - now));

    public RoutePlanWindow WithWaitLimit(double now, double? seconds) => seconds is { } limit
        ? this with { WaitUntil = Math.Min(WaitUntil ?? planUntil, now + Math.Max(0, limit)) } : this;

    // An active trip can replan on a partial map once the refreshed visit has compared its geometry.
    public static RoutePlanWindow ForTrip(Trip trip, double now, RoutePlanWindow? pendingReplan = null)
        => trip.Phase == TripPhase.Planning ? trip.InitialPlanWindow with { MapRetryReason = pendingReplan?.MapRetryReason }
            : pendingReplan ?? trip.ArrivalWindow ?? new RoutePlanWindow(now) { VerifyOnly = true, WaitUntil = null };

    // Leave a changed-geometry retry three seconds and allow a frame to publish even when a query uses its full wait.
    public TimeSpan QueryTime(double now, bool retry) => Remaining(now + (retry ? 0.5 : 3.5));
    public bool CanRetry(double now) => QueryTime(now, retry: true) >= TimeSpan.FromSeconds(1);

    public MapQueryAction ReviewMap(bool current, bool revisionChanged, TripPlan? plan, double now)
    {
        if (!current) MapRetryReason = L("The map for this route is still being checked.");
        else if (plan is { NeedsTiles: true }) MapRetryReason = plan.Failure;
        if (current && (!revisionChanged || plan?.Failure == null)) return MapQueryAction.Publish;
        if (CanRetry(now)) return MapQueryAction.Retry;
        return current ? MapQueryAction.Publish : MapQueryAction.Expire;
    }

    public RoutePlanStep Decide(RouteCoverage coverage, double now)
    {
        if (coverage == RouteCoverage.Unavailable) return RoutePlanStep.Unavailable;
        if (coverage == RouteCoverage.Unverified)
        {
            // A worker can first see a refresh well into its search. Keep this first observation's deadline across retargets.
            WaitUntil ??= Math.Min(planUntil, now + MapWait);
            return now < WaitUntil ? RoutePlanStep.Wait : RoutePlanStep.MapExpired;
        }
        if (now >= planUntil || MapRetryReason != null && !CanRetry(now)) return RoutePlanStep.TimedOut;
        return coverage == RouteCoverage.Covered || VerifyOnly || now >= WaitUntil ? RoutePlanStep.Plan : RoutePlanStep.Wait;
    }
}
