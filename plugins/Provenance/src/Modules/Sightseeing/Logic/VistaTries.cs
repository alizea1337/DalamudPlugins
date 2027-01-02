using System.Numerics;

namespace Provenance.Modules.Sightseeing.Logic;

/// <summary>One way of getting into a vista's spot.</summary>
public enum VistaTry
{
    /// <summary>A dive to the Level point (<see cref="VistaDive"/>).</summary>
    Dive,
    /// <summary>A flight that comes down anywhere inside the area.</summary>
    Inside,
    /// <summary>A flight that comes down on the Level point itself, from where the character sets out.</summary>
    OnPoint,
    /// <summary>The ordinary trip: to the ground nearest the Level point, then the short walk into the spot.</summary>
    Trip,
    /// <summary>The landing on the Level point, from where the ordinary trip ended.</summary>
    OnPointAfter,
}

/// <summary>How a try ended that didn't bring the character into the spot.</summary>
public enum TryEnd
{
    /// <summary>The map has no such way: nothing moved.</summary>
    Refused,
    /// <summary>The map couldn't be asked within the trip's wait (still being built), or the character can't fly right now: nothing moved.</summary>
    NotReady,
    /// <summary>The trip failed on its way.</summary>
    Moved,
    /// <summary>The trip ended, but the character doesn't stand in the spot and couldn't step into it.</summary>
    CantStand,
}

/// <summary>
/// The order in which a vista is tried. A flight into its area comes first, then one onto its Level point, then the ordinary trip and, from
/// where that ended, the landing on the point once more: a flight refused where the character set out can work from there. Only a landing
/// on the point that moved the character uses up the vista's one. Each try comes at most once, so there is always an end.
/// </summary>
/// <param name="dives">The vista lies under water, and the character may dive to it.</param>
/// <param name="lands">A flight may land there: flying is allowed, and it is neither a jump puzzle nor under water.</param>
/// <param name="walksIn">The character is near and a walk ends inside: it walks in rather than taking off.</param>
public sealed class VistaTries(bool dives, bool lands, bool walksIn)
{
    /// <summary>Down this close beside the area, in yalms, the character steps in on foot.</summary>
    private const float StepInFrom = 3f;

    private bool pointUsed;

    public VistaTry Now { get; private set; } = dives ? VistaTry.Dive : lands && !walksIn ? VistaTry.Inside : VistaTry.Trip;

    /// <summary>On to the next try after the one under way ended; false when that was the last.</summary>
    public bool Next(TryEnd end)
    {
        VistaTry? next = Now switch
        {
            VistaTry.Dive when end != TryEnd.CantStand => VistaTry.Trip,
            VistaTry.Inside => end == TryEnd.Refused ? VistaTry.OnPoint : VistaTry.Trip,
            VistaTry.OnPoint => VistaTry.Trip,
            VistaTry.Trip when end == TryEnd.CantStand && lands && !pointUsed => VistaTry.OnPointAfter,
            _ => null,
        };
        pointUsed |= Now == VistaTry.OnPoint && end is TryEnd.Moved or TryEnd.CantStand;
        if (next is not { } to) return false;
        Now = to;
        return true;
    }

    /// <summary>
    /// A landing that came down just outside the area, at a height inside it: the visit's short walk leads in. A flight plans as little
    /// as a third of a yalm to the edge, and a mount may come down a little beside its spot.
    /// </summary>
    public static bool StepsIn(VistaVolume volume, Vector3 feet) => volume.HorizontalMargin(feet) >= -StepInFrom && volume.VerticalMargin(feet) >= 0;
}
