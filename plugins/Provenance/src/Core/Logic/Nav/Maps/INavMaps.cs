using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>Whether a question to the maps could be answered.</summary>
public enum NavStatus : byte
{
    /// <summary>Answered from a map built where the question needs it (the answer itself may still be "nothing there").</summary>
    Ready,
    /// <summary>The tiles the question needs aren't built yet; they are now built first. Ask again shortly.</summary>
    NotReady,
    /// <summary>Provenance's own navigation is switched off.</summary>
    Off,
    /// <summary>This zone has no map (nothing to stand on, or it couldn't be read).</summary>
    NotMapped,
    /// <summary>A flight question where nobody flies: no flight map is made here.</summary>
    NoFlightHere,
    /// <summary>
    /// People fly here, but the zone's flight map couldn't be made (the log says why): a trip can still go on the ground
    /// (stage 3 falls back to it with a plain word).
    /// </summary>
    NoFlightMap,
    /// <summary>A known solid plot gate could not be placed safely in this ward.</summary>
    WardUnavailable,
}

internal static class MapReadiness
{
    internal static string? Reason(NavStatus status) => status switch
    {
        NavStatus.Off => L("Provenance's own navigation is switched off."),
        NavStatus.WardUnavailable => L("The map for this ward is unavailable: a plot gate couldn't be located."),
        NavStatus.NotMapped => L("This zone has no map (Provenance's navigation doesn't cover it)."),
        _ => null,
    };
}

/// <summary>An answer of the maps: its status and, when there is one, the value.</summary>
public readonly record struct NavAnswer<T>(NavStatus Status, T Value)
{
    public bool IsReady => Status == NavStatus.Ready;
}

/// <summary>The last path asked for, for "Show the path and map".</summary>
public sealed record MapPath(IReadOnlyList<Vector3> Points, bool Flying, DateTime At, MapPath? Next = null);

/// <summary>What the zone's map counts: tiles built, taken from the saved map, with a problem, failed.</summary>
public readonly record struct MapCounts(int Built, int Loaded, int Problems, int Failed, bool FlightLoaded);

/// <summary>
/// The maps of the zone the character is in, as the rest of Provenance asks them: the nearest walkable point, the
/// height of the ground, whether a straight walk is clear, a path on the ground, and a path through the air. A
/// question whose tiles aren't built yet is answered <see cref="NavStatus.NotReady"/> and those tiles are built
/// before any other. The quick questions answer at once and may be asked on the framework thread; the two path
/// searches run on the thread pool and wait for their tiles at most as long as they are told.
/// </summary>
public interface INavMaps
{
    /// <summary>Where the zone's map stands.</summary>
    MapProgress Progress { get; }

    /// <summary>The walkable point nearest <paramref name="point"/> within the box; a Ready answer with null when there is none.</summary>
    NavAnswer<Vector3?> Nearest(Vector3 point, float halfXz, float halfY, bool walkOnly = false);

    /// <summary>The height of the ground at (x, z) nearest <paramref name="nearY"/>, within <paramref name="within"/>.</summary>
    NavAnswer<float?> HeightAt(float x, float z, float nearY, float within = 4f, bool walkOnly = false);

    /// <summary>Whether one can walk straight from a to b on the ground map.</summary>
    NavAnswer<bool> Walkable(Vector3 a, Vector3 b);

    /// <summary>Whether the ground goes straight on from a to b itself, not only to ground near it.</summary>
    NavAnswer<bool> WalkableTo(Vector3 a, Vector3 b);

    /// <summary>A path on the ground. Waits up to <paramref name="wait"/> (at most a minute) for the tiles it needs.</summary>
    Task<NavAnswer<GroundPath?>> FindPath(Vector3 from, Vector3 to, TimeSpan wait, CancellationToken cancel = default);

    /// <summary>A standalone air or water query that draws its result. Waits up to <paramref name="wait"/>
    /// (at most a minute) for the flight map. A trip checks its candidates on the air map directly.</summary>
    Task<NavAnswer<AirPath?>> FlyPath(Vector3 from, Vector3 to, AirMode mode, TimeSpan wait, CancellationToken cancel = default);

    /// <summary>The chosen trip or standalone path to draw. Null when there is no drawable leg.</summary>
    MapPath? LastPath { get; }
}
