using System;
using System.Collections.Generic;
using System.Numerics;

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
        var radius = GroundSettings.Game.AgentRadius;
        foreach (var gate in gates)
            if (gate.Grown(radius).IntersectsSegment(from, from + delta)) return true;
        return false;
    }
}
