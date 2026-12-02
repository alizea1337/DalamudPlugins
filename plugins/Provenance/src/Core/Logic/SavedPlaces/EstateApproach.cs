using System;
using System.Numerics;

namespace Provenance.Core.Logic.SavedPlaces;

internal static class EstateApproach
{
    // A house door can be visible from another plot. Only skip the teleport for a short walk.
    private const float NearbyHouse = 30f;
    // The estate aetheryte can be at the far end of a large garden.
    private const float FromLanding = 60f;
    // The entrance effect and its interactable door can be offset, including in height.
    private const float DoorFromEntrance = 12f;

    internal static bool CanWalkToDoor(PlaceKind kind, bool usedEstateTeleport, float distance, bool atApartmentBuilding = false)
        => usedEstateTeleport || atApartmentBuilding ? distance <= FromLanding : kind == PlaceKind.House && distance <= NearbyHouse;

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
