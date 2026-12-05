using System.Numerics;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>
/// How far the nearest wall is from a point of the ground (<see cref="GroundMap.WallDistance"/>). "Wall" is the edge of
/// walkable ground on the map, which already keeps <see cref="GroundSettings.AgentRadius"/> off the real wall or ledge.
/// </summary>
/// <param name="At">The point put on the ground under or over it (its height is the ground's there).</param>
/// <param name="Distance">Across, to the nearest edge of walkable ground; at most the reach asked for.</param>
public readonly record struct WallRoom(Vector3 At, float Distance);

/// <summary>
/// How much room a stretch has to either side (<see cref="GroundMap.FreeWidth"/>): the least, over the probes along it, from
/// the stretch to the edge of walkable ground, each side at most the reach asked for. Left is the side of
/// <see cref="LeftOf"/>.
/// </summary>
public readonly record struct SideRoom(float Left, float Right)
{
    /// <summary>A stretch is probed sideways once in the middle of every piece of at most this many yalms.</summary>
    public const float ProbeStep = 4f;

    /// <summary>Both sides together: the passage's width between the edges of walkable ground.</summary>
    public float Across => Left + Right;

    /// <summary>The level direction a quarter turn from <paramref name="along"/> that counts as left (zero for an upright one).</summary>
    public static Vector3 LeftOf(Vector3 along)
    {
        var side = new Vector3(-along.Z, 0, along.X);
        var length = side.Length();
        return length < 1e-6f ? Vector3.Zero : side / length;
    }

    /// <summary>How many probes a stretch of this length gets (one per <see cref="ProbeStep"/>, at least one).</summary>
    public static int Probes(float length) => length <= ProbeStep ? 1 : (int)System.MathF.Ceiling(length / ProbeStep - 1e-4f);
}
