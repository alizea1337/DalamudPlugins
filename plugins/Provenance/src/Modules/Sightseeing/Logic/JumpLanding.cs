using System;
using System.Numerics;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>What the floor between two spots looks like to collision rays: walkable, unseen (no ray hit), or a gap or obstacle.</summary>
internal enum JumpFloorPath { Supported, Unavailable, Blocked }

internal static class JumpLanding
{
    /// <summary>
    /// After an observed touchdown and settling at the expected height: may the character walk onto the recorded point? The
    /// recorded point is a known landing, so an unseen floor is no veto there; a visible gap always is. Never a walk between
    /// different ledges.
    /// </summary>
    public static bool CanCorrect(Vector3 from, Vector3 target, bool recorded, JumpFloorPath floor)
        => floor != JumpFloorPath.Blocked && JumpPosition.OnPoint(from, target, 1f, floor == JumpFloorPath.Supported ? 0.3f : 0.1f)
        && (recorded || floor == JumpFloorPath.Supported);

    /// <summary>Metres across and in height a settled landing may sit off its point and still count when it can't be walked onto.</summary>
    public const float CloseAcross = 0.35f, CloseHeight = 0.3f;

    /// <summary>A settled landing near enough its point to jump on from where it stands (a hop onto a sloping roof).</summary>
    public static bool CloseFoothold(Vector3 position, Vector3 target) => JumpPosition.OnPoint(position, target, CloseAcross, CloseHeight);

    /// <summary>A refused launch on its own ledge or a blocked correction is not a fall: still beside the missed leg or the one before.</summary>
    public static bool RetainedFoothold(JumpRoute route, Vector3 position, int missedLeg)
    {
        for (var leg = Math.Max(1, missedLeg - 1); leg <= Math.Min(missedLeg, route.Length - 1); leg++)
            if (JumpPosition.OnPoint(position, route[leg].Point, 1f, 0.1f)) return true;
        return false;
    }

    /// <summary>Back down at street level by the entrance (within 2 of its height), where ordinary travel can take over.</summary>
    public static bool IsAtRouteGroundLevel(Vector3 position, Vector3 routeStart) => MathF.Abs(position.Y - routeStart.Y) <= 2f;
}

/// <summary>A walking-pace correction on a ledge stops at the first frame off the ground or off its height band.</summary>
internal sealed class JumpCorrectionGuard(Vector3 from, Vector3 target)
{
    public bool LostFooting(JumpSample sample)
        => sample.Airborne || sample.Position.Y < MathF.Min(from.Y, target.Y) - 0.08f || sample.Position.Y > MathF.Max(from.Y, target.Y) + 0.15f;
}

internal static class JumpSurface
{
    /// <summary>A hit surface one can stand on (under about 53 degrees); a primitive collider gives only its normal.</summary>
    public static bool IsWalkable(Vector3 v1, Vector3 v2, Vector3 v3, Vector3 colliderNormal)
    {
        var normal = Vector3.Cross(v2 - v1, v3 - v1);
        if (normal.LengthSquared() < 0.000001f) normal = colliderNormal;
        return normal.LengthSquared() > 0.000001f && MathF.Abs(Vector3.Normalize(normal).Y) >= 0.6f;
    }
}

internal static class RecordedAirMotion
{
    /// <summary>The jumping flag also covers walking off a ledge: a recorded "jump" that never rose is a drop.</summary>
    public static bool IsDrop(float takeoffHeight, float apexHeight, float landingHeight)
        => apexHeight <= takeoffHeight + 0.15f && landingHeight < takeoffHeight - 0.3f;
}
