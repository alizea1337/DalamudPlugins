using System;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Provenance.Modules.Sightseeing.Logic;
using ClientCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace Provenance.Modules.Sightseeing.Game;

/// <summary>
/// A climb's collision questions, answered by the game's own collision rays (<c>BGCollisionModule.RaycastMaterialFilter</c>,
/// FFXIVClientStructs, MIT) against what is loaded around the character: no layout file is read. The ray layout follows
/// grindless autosightseeinglog's JumpFooting (used with its author's written permission). Framework thread only.
/// </summary>
internal sealed class JumpGround : IJumpGround
{
    public float? RunUpRoom(Vector3 from, Vector3 target, float scanMeters, float slope)
    {
        // Floor the ray can't see under a settled character proves no lack of runway: the recorded run-up then caps it.
        if (!HasFloor(from)) return null;
        var line = new Vector3(target.X - from.X, 0f, target.Z - from.Z);
        var length = line.Length();
        if (length < 0.05f) return 0f;
        var direction = line / length;
        var available = 0f;
        var previous = from;
        for (var distance = 0.05f; distance <= MathF.Min(scanMeters, length - 0.1f); distance += 0.05f)
        {
            var point = from + direction * distance + Vector3.UnitY * (distance * slope);
            var segment = point - previous;
            if (!HasFloor(point) || BGCollisionModule.RaycastMaterialFilter(previous + Vector3.UnitY * 0.5f, Vector3.Normalize(segment), out _, segment.Length()))
                break;
            available = distance;
            previous = point;
        }
        return MathF.Max(0f, available - 0.05f);
    }

    public JumpFloorPath InspectWalk(Vector3 from, Vector3 to)
    {
        var distance = Vector3.Distance(from, to);
        if (distance > 2f || MathF.Abs(from.Y - to.Y) > 0.3f) return JumpFloorPath.Blocked;
        if (distance >= 0.1f && BGCollisionModule.RaycastMaterialFilter(from + Vector3.UnitY * 0.5f, (to - from) / distance, out _, distance))
            return JumpFloorPath.Blocked;
        if (!HasFloor(from)) return JumpFloorPath.Unavailable;
        var samples = Math.Max(1, (int)MathF.Ceiling(distance / 0.1f));
        for (var i = 0; i <= samples; i++)
            if (!HasFloor(Vector3.Lerp(from, to, i / (float)samples))) return JumpFloorPath.Blocked;
        return JumpFloorPath.Supported;
    }

    public Vector3? FloorNear(Vector3 expected)
        => BGCollisionModule.RaycastMaterialFilter(expected + Vector3.UnitY * 0.4f, -Vector3.UnitY, out var hit, 0.8f)
           && JumpSurface.IsWalkable(hit.V1, hit.V2, hit.V3, hit.Normal) ? hit.Point : null;

    public bool Clear(Vector3 from, Vector3 to)
    {
        var line = to - from;
        var length = line.Length();
        if (length < 0.001f) return true;
        return !BGCollisionModule.RaycastMaterialFilter(from + Vector3.UnitY * 0.4f, line / length, out _, length)
               && !BGCollisionModule.RaycastMaterialFilter(from + Vector3.UnitY, line / length, out _, length);
    }

    private static bool HasFloor(Vector3 point)
        => BGCollisionModule.RaycastMaterialFilter(point + Vector3.UnitY * 0.3f, -Vector3.UnitY, out var hit, 0.6f)
           && JumpSurface.IsWalkable(hit.V1, hit.V2, hit.V3, hit.Normal);
}

/// <summary>The character as a climb sees it, read fresh each frame (framework thread, no pointer kept).</summary>
internal static unsafe class JumpBody
{
    public const uint Sprint = 50, Peloton = 1199;

    /// <summary>Off the ground: either jumping condition, or the character's own jump state.</summary>
    public static bool Airborne()
        => Services.Condition[ConditionFlag.Jumping] || Services.Condition[ConditionFlag.Jumping61]
           || Services.Objects.LocalPlayer is { } me && ((ClientCharacter*)me.Address)->IsJumping();

    /// <summary>Sprint or Peloton is on: a run-up would cover more ground than the recording.</summary>
    public static bool SpeedBuff() => Services.Objects.LocalPlayer?.StatusList.Any(s => s.StatusId is Sprint or Peloton) == true;
}
