using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Climb;

/// <summary>
/// The ground of several map tiles joined for a climb: each question goes to the field of the tile under the point, made the
/// first time it is asked for. A field reaches past its tile by the longest jump, so a body or an arc near a tile edge is
/// still read whole from the tile its feet are over.
/// </summary>
internal sealed class TiledGround(GroundSettings settings, Func<TileCoord, JumpField?> make) : IClimbGround
{
    private readonly Dictionary<TileCoord, JumpField?> fields = new();

    /// <summary>The tiles made so far, with the ones that had no ground.</summary>
    public int Tiles => fields.Count;

    private JumpField? At(float x, float z)
    {
        var tile = settings.TileOf(x, z);
        if (!fields.TryGetValue(tile, out var field)) fields[tile] = field = make(tile);
        return field;
    }

    public bool Covers(float x, float z) => At(x, z) is { } field && field.Covers(x, z);

    public bool Floor(Vector3 at, float tolerance, out float height)
    {
        height = 0;
        return At(at.X, at.Z) is { } field && field.Floor(at, tolerance, out height);
    }

    public bool Stand(Vector3 at, Vector3 heading) => At(at.X, at.Z) is { } field && field.Stand(at, heading);

    public bool Clear(Vector3 feet, float horizontalPad, float verticalPad) => At(feet.X, feet.Z) is { } field && field.Clear(feet, horizontalPad, verticalPad);

    public void Floors(float x, float z, List<float> heights)
    {
        if (At(x, z) is { } field) field.Floors(x, z, heights);
        else heights.Clear();
    }
}
