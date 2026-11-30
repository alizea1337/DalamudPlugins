using System;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>Matches a measured displacement to the walking input actually issued on the preceding frame.</summary>
public sealed class TripLearning(LearnedStuck store, Func<long> unixSeconds)
{
    internal const double LongestSampleGap = 0.5;
    private readonly StuckPass pass = new();
    private Trip? following;
    private (Vector3 Position, float Heading, double Time)? previous;

    internal void Observe(Trip? trip, bool wasWalking, NavWorld world, DriverOrder order)
    {
        if (following != trip)
        {
            pass.Reset();
            previous = null;
            following = trip;
        }
        if (trip == null) return;
        var s = world.Character;
        var canObserve = wasWalking && s.MayLearn && !s.Busy && !s.Flying && !s.Diving && world.Input == InputSeen.None
            && !world.OtherNavigator && !world.Talking && !world.Casting;
        var owned = canObserve && world.InjectedLastFrame && previous.HasValue;
        var now = unixSeconds();
        if (owned && trip.GroundFailure is { } failure) store.Fail(world.Territory, s.Position, failure.Heading, failure.Cause, now);

        var progressing = false;
        if (owned && previous is { } last && trip.Phase is TripPhase.Walk or TripPhase.Done)
        {
            var delta = s.Position - last.Position;
            var dt = s.Time - last.Time;
            var horizontal = new Vector2(delta.X, delta.Z).Length();
            // Above normal mounted speed, or a gap in observations: this movement cannot prove a successful pass.
            progressing = dt > 0 && dt <= LongestSampleGap && delta.Length() <= 0.1 + 18 * dt &&
                (horizontal < 0.001f || Vector3.Dot(delta, Heading.Direction(last.Heading)) >= horizontal * MathF.Cos(StuckLimits.OnFoot.ElsewhereAngle));
        }
        pass.Observe(store, world.Territory, s.Position, now, grounded: progressing);
        previous = canObserve && order.Move && trip.Phase == TripPhase.Walk ? (s.Position, order.Heading, s.Time) : null;
    }
}
