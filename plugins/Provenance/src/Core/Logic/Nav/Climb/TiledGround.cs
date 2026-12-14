using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Climb;

/// <summary>
/// The ground of several map tiles joined for a climb: each question goes to the exact ground of the tile under the point,
/// made the first time it is asked for. It reaches past its tile by the longest jump, so a body or an arc near a tile edge
/// is still read whole from the tile its feet are over.
/// </summary>
internal sealed class TiledGround(GroundSettings settings, Func<TileCoord, ExactGround?> make) : IClimbGround
{
    // Read without a lock by every thread; replaced whole, under the lock, when a tile is made.
    private volatile Dictionary<TileCoord, ExactGround?> fields = new();
    private readonly object making = new();

    /// <summary>The tiles made so far, with the ones that had no ground.</summary>
    public int Tiles => fields.Count;

    private ExactGround? At(float x, float z)
    {
        var tile = settings.TileOf(x, z);
        if (fields.TryGetValue(tile, out var field)) return field;
        // Several jumps may be proved at once: the tiles are made one at a time.
        lock (making)
        {
            if (fields.TryGetValue(tile, out field)) return field;
            field = make(tile);
            fields = new Dictionary<TileCoord, ExactGround?>(fields) { [tile] = field };
            return field;
        }
    }

    public bool Covers(float x, float z) => At(x, z) is { } field && field.Covers(x, z);

    public bool Floor(Vector3 at, float tolerance, out float height)
    {
        height = 0;
        return At(at.X, at.Z) is { } field && field.Floor(at, tolerance, out height);
    }

    /// <summary>The distance from a point to the nearest solid triangle, up to <paramref name="within"/>; zero off the ground.</summary>
    public float SolidGap(Vector3 p, float within) => At(p.X, p.Z)?.SolidGap(p, within) ?? 0;

    public bool Clear(Vector3 feet, float horizontalPad, float verticalPad) => At(feet.X, feet.Z) is { } field && field.Clear(feet, horizontalPad, verticalPad);

    public void Floors(float x, float z, List<float> heights)
    {
        if (At(x, z) is { } field) field.Floors(x, z, heights);
        else heights.Clear();
    }
}
