using System;
using System.Numerics;

namespace Provenance.Core.Logic.SavedPlaces;

/// <summary>How a trip gets to the way into a house or apartment from where the character stands.</summary>
internal enum WayIn
{
    /// <summary>Walk to the door in sight.</summary>
    Door,
    /// <summary>The door isn't in sight yet: walk to the plot's entrance, where it shows.</summary>
    PlotEntrance,
    /// <summary>Landed at the estate: the door shows once the area has loaded.</summary>
    WaitForDoor,
    /// <summary>Teleport to the estate.</summary>
    Teleport,
}

internal static class EstateApproach
{
    // On foot that's about 8 seconds, a teleport and its landing over 12. The estate aetheryte can be this far from the door too.
    private const float WalkWithin = 60f;
    // The entrance effect and its interactable door can be offset, including in height.
    private const float DoorFromEntrance = 12f;

    internal static bool CanWalkToDoor(PlaceKind kind, bool usedEstateTeleport, float distance, bool atApartmentBuilding = false)
        => (usedEstateTeleport || atApartmentBuilding || kind == PlaceKind.House) && distance <= WalkWithin;

    /// <param name="doorInReach">The place's own door is in sight and near enough (<see cref="CanWalkToDoor"/>).</param>
    /// <param name="toPlotEntrance">How far the saved plot's entrance is; null when it isn't known from here.</param>
    /// <param name="walkFailed">A walk there without the teleport was tried and led to no door.</param>
    internal static WayIn Next(bool doorInReach, float? toPlotEntrance, bool usedEstateTeleport, bool walkFailed)
    {
        if (walkFailed && !usedEstateTeleport) return WayIn.Teleport;
        if (doorInReach) return WayIn.Door;
        if (usedEstateTeleport) return WayIn.WaitForDoor;
        return toPlotEntrance <= WalkWithin ? WayIn.PlotEntrance : WayIn.Teleport;
    }

    /// <summary>
    /// Whether a walk that didn't get to the door is followed by the teleport: not when the player or another plugin took over the
    /// character, nor once it's out of the ward (the player went elsewhere).
    /// </summary>
    internal static bool TeleportAfterWalk(bool usedEstateTeleport, bool inWard, bool stoppedByPlayer, bool steeredByOther)
        => !usedEstateTeleport && inWard && !stoppedByPlayer && !steeredByOther;

    internal static bool IsPlotDoor(ReadOnlySpan<Vector3> entrances, int plot, Vector3 door)
    {
        var entrance = entrances[plot];
        var delta = door - entrance;
        if (entrance == Vector3.Zero || !(MathF.Abs(delta.Y) <= DoorFromEntrance &&
            delta.X * delta.X + delta.Z * delta.Z <= DoorFromEntrance * DoorFromEntrance)) return false;
        var distance = delta.LengthSquared();
        for (var i = 0; i < entrances.Length; i++)
        {
            if (i != plot && entrances[i] != Vector3.Zero && Vector3.DistanceSquared(entrances[i], door) <= distance) return false;
        }
        return true;
    }
}
