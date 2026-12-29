using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Run;

/// <summary>What /prov flag does.</summary>
public enum FlagStep
{
    /// <summary>The flag is in this zone: walked or flown to.</summary>
    Walk,
    /// <summary>It is in another zone: a trip of its own (<c>PlayerTrip</c>).</summary>
    Travel,
    NoFlag,
    /// <summary>Something works with the character.</summary>
    Working,
    /// <summary>A run is paused: a trip out of the zone would take the character away from it.</summary>
    Paused,
    /// <summary>In a housing district, whose maps don't say which ward is meant.</summary>
    Ward,
    /// <summary>Nothing leads there: a duty, an instance, a room.</summary>
    Closed,
}

/// <summary>What /prov flag does, from where the flag lies and what is under way.</summary>
public static class FlagTrip
{
    /// <param name="flagZone">The zone the flag is in; null without a flag.</param>
    /// <param name="ward">That zone is a housing district.</param>
    /// <param name="closed">No aetheryte, aethernet stop or zone line leads into that zone, unlocked or not, or it is a duty's.</param>
    public static FlagStep Decide(uint here, uint? flagZone, bool ward, bool closed, bool working, bool paused)
        => working ? FlagStep.Working
            : flagZone is not { } zone ? FlagStep.NoFlag
            : zone == here ? FlagStep.Walk
            : paused ? FlagStep.Paused
            : ward ? FlagStep.Ward
            : closed ? FlagStep.Closed
            : FlagStep.Travel;
}

/// <summary>The floors over each other at a map flag, which has no height of its own.</summary>
public static class FlagFloors
{
    /// <summary>Floors nearer to each other than this are one (steps, a slope, a kerb).</summary>
    private const float Apart = 3f;
    /// <summary>How far over and under the character floors are looked for, and in what steps.</summary>
    private const float Reach = 200f, Step = 4f;

    /// <summary>The heights of the floors at a spot, from the lowest up.</summary>
    /// <param name="near">The map's ground at the spot nearest a height, no further from it than the second value.</param>
    /// <param name="middle">The character's height.</param>
    public static IReadOnlyList<float> At(Func<float, float, float?> near, float middle)
    {
        var floors = new List<float>();
        for (var y = middle - Reach; y <= middle + Reach; y += Step)
            if (near(y, Step / 2) is { } floor && (floors.Count == 0 || floor - floors[^1] >= Apart)) floors.Add(floor);
        return floors;
    }

    /// <summary>How far over (or, below zero, under) the character the nearest other floor is; null where there is only the one.</summary>
    public static float? Other(IReadOnlyList<float> floors, float standing)
    {
        float? nearest = null;
        foreach (var floor in floors)
            if (MathF.Abs(floor - standing) >= Apart && (nearest is not { } n || MathF.Abs(floor - standing) < MathF.Abs(n))) nearest = floor - standing;
        return nearest;
    }
}
