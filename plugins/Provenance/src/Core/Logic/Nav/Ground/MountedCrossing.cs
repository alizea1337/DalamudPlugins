using System;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>A mount reaches the walker's target early. Check every height it can occupy while it slows down,
/// and a continuous clear floor all the way to the furthest landing if it keeps its speed.</summary>
internal static class MountedCrossing
{
    public static bool Clear(JumpField field, GroundSettings settings, Vector3 start, Vector3 target, Vector3 direction, bool drop)
    {
        var slow = drop ? JumpSettings.DropSpeed : JumpSettings.RunSpeed;
        var fast = drop ? JumpSettings.MountedDropSpeed : JumpSettings.MountedRunSpeed;
        var crouch = drop ? 0 : JumpSettings.CrouchTime;
        var up = drop ? 0 : JumpSettings.UpSpeed;
        var gravity = JumpSettings.Gravity;
        var peak = up / gravity;
        var land = (up + MathF.Sqrt(MathF.Max(0, up * up - 2 * gravity * (target.Y - start.Y)))) / gravity;
        var early = drop ? 0 : JumpSettings.KeyWindow;
        var late = drop ? 0 : 0.101f;
        var release = Vector3.Dot(target - start, direction) - 0.1f;
        var firstFloor = MathF.Min(release, slow * (crouch + land) - early);
        var lastFloor = fast * (crouch + land + JumpSettings.LandingTime) + late;
        var pieces = Math.Max(1, (int)MathF.Ceiling((lastFloor + early) / MathF.Min(0.25f, settings.CellSize)));
        var width = (lastFloor + early) / pieces;
        float Y(float t) => start.Y + (up - gravity * t * 0.5f) * t;

        for (var i = 0; i < pieces; i++)
        {
            var a = i * width - early;
            var b = a + width;
            var point = start + direction * ((a + b) * 0.5f);
            var first = Math.Clamp((a - late) / fast - crouch, 0, land);
            var last = b >= release ? land : Math.Clamp((b + early) / slow - crouch, 0, land);
            var low = MathF.Min(Y(first), Y(last));
            var high = first <= peak && peak <= last ? Y(peak) : MathF.Max(Y(first), Y(last));
            point.Y = (low + high) * 0.5f;
            if (!field.Clear(point, width * 0.5f, (high - low) * 0.5f)) return false;

            if (!drop && first == 0)
            {
                point.Y = start.Y;
                if (!field.Floor(point, 0.05f, out _)) return false;
            }
            if (b < firstFloor) continue;
            point.Y = target.Y;
            if (!field.Floor(point, settings.CellHeight + 0.01f, out point.Y) || !field.Stand(point, direction)) return false;
        }
        return true;
    }
}
