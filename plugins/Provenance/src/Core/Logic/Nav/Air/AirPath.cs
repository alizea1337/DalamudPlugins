using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Air;

/// <summary>What a path may move through.</summary>
public enum AirMode : byte
{
    /// <summary>Air only: the top of water is a floor.</summary>
    Fly,
    /// <summary>Water only.</summary>
    Dive,
    /// <summary>Both; where the path goes through the top of water, its points say so.</summary>
    Either,
}

/// <summary>What fills a stretch of free space.</summary>
public enum AirMedium : byte { Air, Water }

/// <summary>How a request ended.</summary>
public enum AirEnd : byte
{
    /// <summary>The path leads all the way from the start to the goal.</summary>
    Complete,
    /// <summary>There is no path; <see cref="AirPath.Reason"/> says why. Never a part of one.</summary>
    NoRoute,
}

/// <summary>Why there is no path.</summary>
public enum AirReason : byte
{
    None,
    /// <summary>The start is not in free space (snap it first).</summary>
    StartNotFree,
    /// <summary>The goal is not in free space (snap it first).</summary>
    GoalNotFree,
    /// <summary>Start and goal lie in free spaces that don't join: known at once, without a search.</summary>
    DifferentRegions,
    /// <summary>The search settled as many places as it may (<see cref="AirSettings.SearchLimit"/>) without arriving.</summary>
    SearchLimit,
}

/// <summary>One corner of a path and what it lies in. Two corners in a row at one spot, one in air and one in water, are where the path goes through the surface.</summary>
public readonly record struct AirPoint(Vector3 Position, AirMedium Medium);

/// <summary>The answer to one request: straight legs from corner to corner, each of them free with the map's clearance.</summary>
public sealed class AirPath
{
    internal AirPath(AirEnd end, AirReason reason, IReadOnlyList<AirPoint> points, float length, int settled)
    {
        End = end;
        Reason = reason;
        Points = points;
        Length = length;
        Settled = settled;
    }

    public AirEnd End { get; }
    public AirReason Reason { get; }
    /// <summary>Start, corners and goal; empty when there is no route.</summary>
    public IReadOnlyList<AirPoint> Points { get; }
    /// <summary>Of all legs together, in yalms.</summary>
    public float Length { get; }
    /// <summary>How many places the search settled (0 where none was needed): what a request cost.</summary>
    public int Settled { get; }

    public bool Complete => End == AirEnd.Complete;

    internal static AirPath None(AirReason reason, int settled = 0) => new(AirEnd.NoRoute, reason, Array.Empty<AirPoint>(), 0, settled);
}
