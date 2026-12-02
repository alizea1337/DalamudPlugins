using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Air;

namespace Provenance.Core.Logic.Nav.Ground;

internal static class QuestGates
{
    /// <summary>Whether the next few yalms from the end of a partial path run into an active quest collider.</summary>
    internal static bool BlocksExit(IReadOnlyList<Box3> gates, Vector3 end, Vector3 goal)
    {
        var direction = goal - end;
        var distance = direction.Length();
        if (gates.Count == 0 || distance < 0.01f) return false;
        var from = end + Vector3.UnitY * (GroundSettings.Game.AgentHeight / 2);
        var delta = direction * (MathF.Min(distance, 3f) / distance);
        return BlocksSegment(gates, from, from + delta, new Vector3(GroundSettings.Game.AgentRadius));
    }

    internal static bool BlocksGroundTurn(IReadOnlyList<Box3> gates, Vector3 from, Vector3 to, GroundSettings settings)
    {
        // The character follows the floor, which can rise or fall between the proposed endpoints.
        // Keep the original route anywhere a turn would enter an active gate's horizontal footprint.
        return BlocksSegment(gates, from, to, new(settings.AgentRadius, float.PositiveInfinity, settings.AgentRadius));
    }

    internal static bool BlocksAirTurn(IReadOnlyList<Box3> gates, Vector3 from, Vector3 to, AirSettings settings)
    {
        var side = settings.Widen * settings.Cell;
        return BlocksSegment(gates, from, to, new(side, settings.Margin, side));
    }

    private static bool BlocksSegment(IReadOnlyList<Box3> gates, Vector3 from, Vector3 to, Vector3 halfSize)
    {
        for (var i = 0; i < gates.Count; i++)
        {
            var gate = gates[i];
            if (new Box3(gate.Min - halfSize, gate.Max + halfSize).IntersectsSegment(from, to)) return true;
        }
        return false;
    }
}
