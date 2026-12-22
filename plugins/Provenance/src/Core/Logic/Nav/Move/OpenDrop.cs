using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>Whether something solid (the ground, a wall, a railing) lies within this far along a line, by the game's own collision.</summary>
public delegate bool Solid(Vector3 from, Vector3 way, float length);

/// <summary>
/// Whether the ground really falls away just ahead. The map's ground ends the same way at a wall and at a drop, and where the map isn't
/// built yet; the game's collision tells them apart. A step down of up to about a yalm and a half isn't a drop.
/// </summary>
public static class OpenDrop
{
    /// <summary>The looks ahead (yalms), nearest first: the map's border lies up to about a yalm inside the real edge.</summary>
    private static readonly float[] Looks = { 0.6f, 1.2f, 1.8f };
    /// <summary>
    /// Past the map's border, near the edge by all that is known, only right at the brink: something slanted often lets the character by there.
    /// </summary>
    private static readonly float[] Brink = { 0.2f };
    /// <summary>A wall or a railing is looked for at these heights.</summary>
    private static readonly float[] Rails = { 0.6f, 1.4f };

    public static bool Ahead(Solid solid, Vector3 at, float heading, bool beyondTheMap = false)
    {
        var way = Heading.Direction(heading);
        foreach (var far in beyondTheMap ? Brink : Looks)
        {
            foreach (var up in Rails)
                if (solid(at + Vector3.UnitY * up, way, far)) return false;
            // From a yalm up, and as much deeper as a slope down there would have it.
            if (!solid(at + way * far + Vector3.UnitY, -Vector3.UnitY, 2 + far)) return true;
        }
        return false;
    }
}
