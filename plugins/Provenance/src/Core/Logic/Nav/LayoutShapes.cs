using System.Numerics;

namespace Provenance.Core.Logic.Nav;

/// <summary>What a placed collider is: a mesh from a collision file, or one of the game's simple shapes.</summary>
public enum PieceShape : byte
{
    Mesh,
    Box,
    Sphere,
    Cylinder,
    /// <summary>A flat sheet, solid from its front only.</summary>
    Plane,
    PlaneTwoSided,
}

/// <summary>
/// The game's rules for its simple shapes, in one place for the test bench (reading the layout files) and the plugin
/// (reading the layout from memory).
/// </summary>
public static class LayoutShapes
{
    /// <summary>The unit mesh of a simple shape (<see cref="UnitShapes"/>); null for <see cref="PieceShape.Mesh"/>.</summary>
    public static ColliderMesh? Unit(PieceShape shape) => shape switch
    {
        PieceShape.Box => UnitShapes.Box,
        PieceShape.Sphere => UnitShapes.Sphere,
        PieceShape.Cylinder => UnitShapes.Cylinder,
        PieceShape.Plane => UnitShapes.Plane,
        PieceShape.PlaneTwoSided => UnitShapes.PlaneTwoSided,
        _ => null,
    };

    /// <summary>The game's cylinder is round (its depth follows its width) and its ball has one radius (the width).</summary>
    public static Vector3 Round(PieceShape shape, Vector3 scale) => shape switch
    {
        PieceShape.Cylinder => new Vector3(scale.X, scale.Y, scale.X),
        PieceShape.Sphere => new Vector3(scale.X),
        _ => scale,
    };

    /// <summary>
    /// Where a visible part's simple shape sits inside the part, in the part's own space. The game gives the shape's
    /// box and its own placement: the shape first fills the box, then the placement is applied to it as it stands
    /// (so a scale also pulls the shape towards the part's origin, which is how a tree's trunk is made from the box
    /// round its whole crown). Not stated anywhere; found on the bench by trying the possible readings on shapes whose
    /// model makes the answer plain (tree trunks, a pole at the far end of its sign, an upright stone ring).
    /// </summary>
    /// <param name="bounds">The shape's box, as the game gives it.</param>
    /// <param name="ownScale">The scale of the shape's own placement.</param>
    /// <param name="ownTurnAndMove">The shape's own placement without its scale: the turn, then the move.</param>
    public static Matrix4x4 OnPart(PieceShape shape, Box3 bounds, Vector3 ownScale, in Matrix4x4 ownTurnAndMove)
        => Matrix4x4.CreateScale(Round(shape, bounds.Size * 0.5f * ownScale))
         * Matrix4x4.CreateTranslation(bounds.Centre * ownScale)
         * ownTurnAndMove;
}
