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
    /// <summary>For now, not for good: the map couldn't be asked yet, the character can't fly right now, or it never took off. Nothing moved.</summary>
    NotReady,
    /// <summary>The zone's map didn't come in the trip's whole wait: every other way would wait as long for it again.</summary>
    NoMap,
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
            _ when end == TryEnd.NoMap => null,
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

    /// <summary>How a trip that failed in the vista's zone ended.</summary>
    /// <param name="noMap">It failed still waiting for the zone's map.</param>
    /// <param name="hadAWay">The map gave it a way there.</param>
    /// <param name="moved">It took off or was some yalms on its way.</param>
    /// <param name="passing">It failed for a reason that passes.</param>
    /// <param name="lasting">The map's answer stays the same when asked again.</param>
    public static TryEnd Ended(bool noMap, bool hadAWay, bool moved, bool passing, bool lasting, bool mayFly)
        => noMap ? TryEnd.NoMap : moved ? TryEnd.Moved : hadAWay || passing || !lasting || !mayFly ? TryEnd.NotReady : TryEnd.Refused;

    /// <summary>
    /// What a visit's end says about the try that led to it; null: it is the vista's end. Where a flight came down on a floor that is no good
    /// (the character can't get off the mount there, or the game lets it use no emote), the ordinary trip may still do better.
    /// </summary>
    /// <param name="presses">How often the emote was used at this vista so far.</param>
    public TryEnd? AfterVisit(VisitEnd end, int presses) => end switch
    {
        VisitEnd.CantStand => TryEnd.CantStand,
        VisitEnd.CantDismount or VisitEnd.EmoteRefused when presses == 0 && Now is VistaTry.Inside or VistaTry.OnPoint => TryEnd.CantStand,
        _ => null,
    };

    /// <summary>
    /// A landing that came down just outside the area, at a height inside it: the visit's short walk leads in. A flight plans as little
    /// as a third of a yalm to the edge, and a mount may come down a little beside its spot.
    /// </summary>
    public static bool StepsIn(VistaVolume volume, Vector3 feet) => volume.HorizontalMargin(feet) >= -StepInFrom && volume.VerticalMargin(feet) >= 0;
}
