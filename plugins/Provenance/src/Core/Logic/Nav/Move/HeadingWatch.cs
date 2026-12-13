using System;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// Notices the character turning when the direct drive didn't turn it: the player's turn keys, a right-mouse drag with the
/// "Standard" movement type, a gamepad. A right-click or a camera drag that doesn't turn the character is never counted.
/// Fed once a frame with the character's rotation and the heading the drive steered along since the frame before (null while
/// it held still). Held still, the rotation must stay within <see cref="StillSlack"/> of where it was when the hold began, or
/// where it settled after <see cref="Faced"/>. A hold right after moving (a jump's touchdown) first lets the game finish the turn
/// towards the last steered heading, watched as a moving frame, and takes its reference once the rotation reaches that heading
/// or comes to rest. As while moving, a turn towards that heading is never counted; once past it the hold sees it. Moving, the game turns the character towards the steered heading: the rotation that
/// moves away from it (less what moves back towards it) adds up, and past <see cref="AwaySlack"/> it is a turn. A steered
/// heading that changes while the character keeps its rotation (a re-aim, a new step) adds nothing. In the air the moving check
/// allows <see cref="AirSlack"/>: a jump's aim at its landing point swings round as the character passes over it (it brakes
/// there) and the game's turn in the air lags behind; a stick or right-drag turn in the air is seen only once it passes that.
/// </summary>
internal sealed class HeadingWatch
{
    /// <summary>Radians (about 9 degrees) the rotation may drift while held still.</summary>
    public const float StillSlack = 0.15f;
    /// <summary>Radians (about 17 degrees) the rotation may swing away from the steered heading, all told.</summary>
    public const float AwaySlack = 0.3f;
    /// <summary>Radians (a quarter turn) the rotation may swing away from the steered heading in the air.</summary>
    public const float AirSlack = MathF.PI / 2;

    /// <summary>Frames after <see cref="Faced"/> in which the new rotation settles (the game may apply it a frame late).</summary>
    public const int FaceSettle = 2;

    /// <summary>
    /// Radians a frame under which the rotation counts as at rest; <see cref="RestFrames"/> such frames in a row end a finishing
    /// turn. Small enough that a slow turn of the game's at a high frame rate still moves more each frame.
    /// </summary>
    private const float AtRest = 0.0005f;
    private const int RestFrames = 3;
    /// <summary>Radians within which a finishing turn has reached the last steered heading.</summary>
    private const float OnHeading = 0.02f;

    private float? still, previous, lastSteered, finishing;
    private float away;
    private int settling, restFrames;

    /// <summary>Why the last <see cref="Turned"/> that said true did so, for the log.</summary>
    public string Why { get; private set; } = "";

    /// <summary>Forget everything: the next frame is the first.</summary>
    public void Reset()
    {
        still = previous = lastSteered = finishing = null;
        away = 0;
        settling = restFrames = 0;
        Why = "";
    }

    /// <summary>The drive turned the character itself: the rotation is taken afresh once it has settled (<see cref="FaceSettle"/>).</summary>
    public void Faced()
    {
        still = previous = lastSteered = finishing = null;
        away = 0;
        settling = FaceSettle;
    }

    /// <summary>True when the character turned by itself since the last frame.</summary>
    /// <param name="rotation">The character's rotation now (radians).</param>
    /// <param name="steered">The heading steered along since the last frame, or null while held still.</param>
    /// <param name="airborne">The character is in the air (a jump or a fall).</param>
    public bool Turned(float rotation, float? steered, bool airborne = false)
    {
        var before = previous ?? rotation;
        previous = rotation;
        if (settling > 0)
        {
            settling--;
            still = null;
            away = 0;
            return false;
        }
        if (steered is { } heading)
        {
            still = finishing = null;
            lastSteered = heading;
            if (!Away(rotation, before, heading, airborne ? AirSlack : AwaySlack)) return false;
            Why = $"moving, the rotation swung {away:0.00} away from the steered {heading:0.00} (now {rotation:0.00})";
            return true;
        }
        if (lastSteered is { } last)
        {
            // A hold right after moving (a touchdown, a stop): the game may still be finishing its turn towards the last heading.
            lastSteered = null;
            finishing = last;
            still = null;
            restFrames = 0;
        }
        if (finishing is { } target)
        {
            if (Away(rotation, before, target, AwaySlack))
            {
                Why = $"stopping, the rotation swung {away:0.00} away from the last steered {target:0.00} (now {rotation:0.00})";
                return true;
            }
            restFrames = MathF.Abs(Heading.Wrap(rotation - before)) <= AtRest ? restFrames + 1 : 0;
            if (restFrames < RestFrames && MathF.Abs(Heading.Wrap(target - rotation)) > OnHeading) return false;
            finishing = null;
            away = 0;
            still = rotation;
        }
        away = 0;
        // A hold takes its reference on its first frame (or where a finishing turn ended).
        still ??= rotation;
        var drift = Heading.Wrap(rotation - still.Value);
        if (MathF.Abs(drift) <= StillSlack) return false;
        Why = $"held still, the rotation drifted {drift:0.00} from {still.Value:0.00} to {rotation:0.00}";
        return true;
    }

    /// <summary>Adds up the rotation moving away from <paramref name="heading"/> (less what moves back): true past <paramref name="slack"/>.</summary>
    private bool Away(float rotation, float before, float heading, float slack)
    {
        var moved = Heading.Wrap(rotation - before);
        var toward = MathF.Sign(Heading.Wrap(heading - before));
        // Away from the heading counts up, back towards it counts down; a character already on it may wobble either way.
        away = MathF.Max(0, away - moved * (toward == 0 ? -MathF.Sign(moved) : toward));
        return away > slack;
    }
}
