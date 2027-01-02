using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The corners of a flight the mount is still turned at standing, and those it has to come nearer to than elsewhere before it turns
/// (<see cref="Close"/>). Every other corner is flown at speed: a mount in the air goes along
/// the way it is told at once while its body comes round behind (measured at 3 to 17 yalms a second, turned up to 74 degrees off). To be
/// safe the plan flies the line once with a mount that is carried along its nose while it comes round instead, and marks each corner
/// where that would take it out of the air the map calls free.
/// </summary>
internal static class AirSwing
{
    /// <summary>The mount's speed in the air, how fast its body comes round (230 to 310 degrees a second in the traces), and its run-up from standing.</summary>
    private const float Speed = 20f, TurnRate = 270f * MathF.PI / 180f, RunUp = 0.7f;
    private const float Step = 1 / 30f;
    /// <summary>Off the line by less than this is what following it brings anyway, within the map's own margin.</summary>
    private const float OnTheLine = PathFollower.DefaultReach + 0.1f;
    /// <summary>A line is flown for no longer than this many times what its length takes.</summary>
    private const float Longest = 3f;
    /// <summary>How near to its corner a mount is at the latest when it turns for the next one, and the steps up to that.</summary>
    private static readonly float[] Nearer = [1f, PathFollower.DefaultReach, 0.4f, 0.2f];

    /// <summary>
    /// The corners left nearer to them than elsewhere, and how near: the mount turns for the next corner a little before one
    /// (<see cref="PathFollower.EarlyAt"/>), which cuts its inside, where whatever the way goes round stands. Here as early as that cut stays in the free air.
    /// </summary>
    /// <param name="points">The flight's corners as they are flown.</param>
    /// <param name="clear">Whether the straight line between two points lies in free air.</param>
    public static IReadOnlyDictionary<int, float> Close(IReadOnlyList<Vector3> points, Func<Vector3, Vector3, bool> clear)
    {
        var close = new Dictionary<int, float>();
        for (var i = 1; i < points.Count - 1; i++)
        {
            Vector3 from = points[i - 1], corner = points[i], next = points[i + 1];
            // No free line on from it (down to a landing, which ends closer over the ground than the map calls free): nothing to hold a cut against.
            if (!clear(corner, next)) continue;
            if (!clear(from, corner))
            {
                // Up from the ground the mount hangs over the character, and comes to a first free point beside it from there.
                if (i > 1) continue;
                from.Y = corner.Y;
            }
            Vector3 into = corner - from, on = next - corner;
            float before = into.Length(), after = on.Length();
            if (before < 1e-3f || after < 1e-3f) continue;
            var usual = PathFollower.EarlyAt(MathF.Acos(Math.Clamp(Vector3.Dot(into, on) / (before * after), -1f, 1f)));
            // A piece straight up or down is flown so from where the mount is.
            var lift = Across(corner, next).Length() <= PathFollower.DefaultReach;
            bool Cut(float early)
            {
                var at = corner - into * (MathF.Min(early, before) / before);
                return clear(at, lift ? at with { Y = next.Y } : next);
            }
            if (!Cut(usual)) close[i] = Nearer.FirstOrDefault(n => n < usual && Cut(n), Nearer[^1]);
        }
        return close;
    }

    /// <param name="points">The flight's corners as they are flown.</param>
    /// <param name="clear">Whether the straight line between two points lies in free air.</param>
    /// <param name="close">The corners left nearer to them than elsewhere (<see cref="Close"/>).</param>
    public static IReadOnlySet<int> Stands(IReadOnlyList<Vector3> points, Func<Vector3, Vector3, bool> clear, IReadOnlyDictionary<int, float>? close = null)
    {
        var stands = new HashSet<int>();
        for (var i = 1; i < points.Count - 1; i++)
            if (BackOverAShortWay(points, i)) stands.Add(i);
        var follower = new PathFollower(points, flying: true, Trip.EndArrive) { Close = close ?? TripLeg.NoneClose };
        var at = points[0];
        float? nose = null;
        var running = RunUp;
        // How the mount came to the last corner it passed, to fly on from there again standing.
        (int Corner, Vector3 At, float? Nose, PathFollower Follower) passed = (0, at, null, follower);
        var length = 0f;
        for (var i = 1; i < points.Count; i++) length += Vector3.Distance(points[i - 1], points[i]);
        for (var left = (int)(Longest * (length / Speed + 1) / Step); left > 0 && !follower.Arrived; left--)
        {
            // Swung round a corner without getting to it: the trip turns the mount to it. On from there.
            if (follower.SwungPast) (at, nose) = (follower.Target, null);
            var to = follower.Target - at;
            var before = at;
            if (follower.CanPassVertically(at, lift: true)) (at.Y, running) = (follower.Target.Y, 0);
            else
            {
                var wanted = Heading.Of(to);
                nose = nose is { } n ? Round(n, wanted) : wanted;
                at += Stride(to, nose.Value, ref running);
            }
            var next = follower.Next;
            follower.Advance(before, at);
            if (follower.Next != next)
            {
                if (stands.Contains(follower.Next - 1)) (nose, running) = (null, 0);
                passed = (follower.Next - 1, at, nose, follower.Copy());
            }
            else if (passed.Corner > 0 && !stands.Contains(passed.Corner) && OffTheLine(points, follower.Next, at) is { } on && !clear(on, at))
            {
                stands.Add(passed.Corner);
                (at, nose, follower, running) = (passed.At, passed.Nose, passed.Follower, 0);
            }
        }
        return stands;
    }

    /// <summary>
    /// Whether a mount standing in the air can set off this way in free air whichever way it faces, were it carried along its nose while
    /// it comes round.
    /// </summary>
    public static bool SetsOffClear(Vector3 from, Vector3 towards, Func<Vector3, Vector3, bool> clear)
    {
        for (var turned = -4; turned <= 4; turned++)
        {
            // Just short of right about, so that it comes round over either side.
            var (at, nose, running) = (from, Heading.Wrap(Heading.Of(towards - from) + turned * (MathF.PI / 4 - 0.01f)), 0f);
            for (var left = MathF.PI / TurnRate; left > 0; left -= Step)
            {
                var to = towards - at;
                nose = Round(nose, Heading.Of(to));
                at += Stride(to, nose, ref running);
                if (!clear(from, at)) return false;
            }
        }
        return true;
    }

    private static float Round(float nose, float wanted) => Heading.Wrap(nose + Math.Clamp(Heading.Wrap(wanted - nose), -TurnRate * Step, TurnRate * Step));

    private static Vector3 Stride(Vector3 to, float nose, ref float running)
    {
        running = MathF.Min(RunUp, running + Step);
        var pitch = Heading.Pitch(to);
        return (Heading.Direction(nose) * MathF.Cos(pitch) + Vector3.UnitY * MathF.Sin(pitch)) * MathF.Min(Speed * Step * running / RunUp, to.Length());
    }

    /// <summary>
    /// Back the way it came (the way before a piece straight up or down counts), over less way than the circle a mount turns on is wide:
    /// at speed it could go round the next point instead of to it.
    /// </summary>
    private static bool BackOverAShortWay(IReadOnlyList<Vector3> points, int corner)
    {
        Vector3 to = Across(points[corner - 1], points[corner]), on = Across(points[corner], points[corner + 1]);
        if (to.Length() < OnTheLine && corner > 1) to = Across(points[corner - 2], points[corner - 1]);
        return Vector3.Dot(to, on) < 0 && on.Length() is > OnTheLine and < 2 * Speed / TurnRate;
    }

    private static Vector3 Across(Vector3 from, Vector3 to) => (to - from) with { Y = 0 };

    /// <summary>The point of the line nearest <paramref name="at"/>, on the stretch flown or the one before it; null where the mount is on it.</summary>
    private static Vector3? OffTheLine(IReadOnlyList<Vector3> points, int next, Vector3 at)
    {
        Vector3? nearest = null;
        var least = float.MaxValue;
        for (var i = Math.Max(1, next - 1); i <= next; i++)
        {
            var along = points[i] - points[i - 1];
            var share = along.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector3.Dot(at - points[i - 1], along) / along.LengthSquared(), 0, 1);
            var on = points[i - 1] + along * share;
            var off = Vector3.Distance(on, at);
            if (off <= OnTheLine) return null;
            if (off < least) (least, nearest) = (off, on);
        }
        return nearest;
    }
}
