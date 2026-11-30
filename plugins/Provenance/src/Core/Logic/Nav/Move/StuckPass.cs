using System;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>Evidence for one trip. A crossing enters from behind, passes within a yalm of the spot and
/// continues ahead of it. Pauses in observation, side trips and large position jumps break the evidence.</summary>
public sealed class StuckPass
{
    private enum Stage : byte { Waiting, Approaching, Crossed, Healed }
    private const float Headway = 0.75f;
    private uint territory;
    private StuckSpot[] spots = [];
    private Stage[] stages = [];
    private Vector3? previous;

    public void Reset()
    {
        territory = 0;
        previous = null;
        spots = [];
        stages = [];
    }

    public bool Observe(LearnedStuck store, uint zone, Vector3 position, long now, bool grounded)
    {
        if (zone != territory)
        {
            Reset();
            territory = zone;
            spots = store.For(zone, now);
            stages = spots.Length == 0 ? [] : new Stage[spots.Length];
        }
        if (spots.Length == 0) return false;
        var from = previous;
        previous = grounded && LearnedStuck.ValidPosition(position) ? position : null;
        if (previous == null || from == null || Vector3.DistanceSquared(from.Value, position) > 16f)
        {
            for (var i = 0; i < stages.Length; i++)
                if (stages[i] != Stage.Healed) stages[i] = Stage.Waiting;
            return false;
        }

        var changed = false;
        for (var i = 0; i < spots.Length; i++)
        {
            var spot = spots[i];
            if (stages[i] == Stage.Healed || spot.Link != 0) continue;
            var start = from.Value - spot.Position;
            var end = position - spot.Position;
            var direction = Heading.Direction(spot.Heading);
            var before = Vector3.Dot(start, direction);
            var after = Vector3.Dot(end, direction);
            // Stay in the one-yalm corridor around the heading, including its height.
            if ((end - direction * after).LengthSquared() > 1f || (start - direction * before).LengthSquared() > 1f || after < before)
            {
                stages[i] = Stage.Waiting;
                continue;
            }
            if (before <= -Headway) stages[i] = Stage.Approaching;
            if (stages[i] == Stage.Approaching && before <= 0 && after >= 0) stages[i] = Stage.Crossed;
            if (stages[i] != Stage.Crossed || after < Headway) continue;
            stages[i] = Stage.Healed;
            changed |= store.Passed(zone, spot, now);
        }
        return changed;
    }
}
